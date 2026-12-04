#nullable enable

using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using DevExpress.ExpressApp;
using DevExpress.Persistent.Base;
using FileSystemData.Archivi;

namespace FileSystemData.Archivi;

/// <summary>
/// I file su Azure Blob Storage. Il nome del blob è l'ID del FileSystemStoreObject e
/// non cambia mai: nome del file e cartella sono metadati, il tipo di contenuto è l'intestazione HTTP.
/// Rinominare cambia i metadati; sostituire il file riscrive lo stesso blob (con il versioning dello
/// Storage Account la versione precedente resta). Eliminare cancella anche versioni e snapshot.
/// </summary>
public sealed class ArchivioBlob : IArchivioFile
{
    public const string MetadatoNomeFile = "nomefile";
    public const string MetadatoCartella = "cartella";

    private const string MessaggioNonRaggiungibile =
        "Non è stato possibile salvare il file nell'archivio dei documenti. Riprova tra qualche minuto; se il problema continua avvisa l'assistenza.";

    private readonly BlobContainerClient container;

    // Dimensione dei blob (null = non c'è) per pochi secondi: Esiste si usa nei criteri di visibilità e
    // negli elenchi, una chiamata HTTP per ogni lettura sarebbe troppo. Salva, Elimina e Rinomina la
    // aggiornano; un'altra istanza del portale vede le modifiche dopo al massimo DurataCache.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (long? Dimensione, DateTime Scade)> cache = new();
    public static TimeSpan DurataCache { get; set; } = TimeSpan.FromSeconds(30);

    public ArchivioBlob(BlobContainerClient container)
    {
        this.container = container;
    }

    public string Nome => "Blob";

    public BlobContainerClient Container => container;

    public static string NomeBlob(RiferimentoFile file) => file.ID.ToString();

    private BlobClient Blob(RiferimentoFile file) => container.GetBlobClient(NomeBlob(file));

    public bool Esiste(RiferimentoFile file) => file.ID != Guid.Empty && Dimensione(file) is not null;

    public long? Dimensione(RiferimentoFile file)
    {
        if (cache.TryGetValue(file.ID, out var voce) && voce.Scade > DateTime.UtcNow)
        {
            return voce.Dimensione;
        }
        long? dimensione;
        try
        {
            dimensione = Blob(file).GetProperties().Value.ContentLength;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            dimensione = null;
        }
        cache[file.ID] = (dimensione, DateTime.UtcNow + DurataCache);
        return dimensione;
    }

    public Stream Apri(RiferimentoFile file)
    {
        try
        {
            return Blob(file).OpenRead(new BlobOpenReadOptions(allowModifications: false));
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new FileNotFoundException($"Il file {file.ID} non è nell'archivio.", NomeBlob(file), ex);
        }
    }

    public long Salva(RiferimentoFile file, Stream contenuto)
    {
        var blob = Blob(file);
        cache.TryRemove(file.ID, out _);
        var attesi = contenuto.CanSeek ? contenuto.Length - contenuto.Position : -1;
        try
        {
            var inizio = contenuto.CanSeek ? contenuto.Position : 0;
            var opzioni = new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = TipoContenuto(file.FileName) },
                Metadata = Metadati(file),
            };
            try
            {
                blob.Upload(contenuto, opzioni);
            }
            catch (RequestFailedException ex) when (ex.ErrorCode == BlobErrorCode.ContainerNotFound && contenuto.CanSeek)
            {
                container.CreateIfNotExists();
                contenuto.Position = inizio;
                blob.Upload(contenuto, opzioni);
            }
            var scritti = blob.GetProperties().Value.ContentLength;
            if (attesi >= 0 && scritti != attesi)
            {
                // Non succede con un caricamento riuscito: per sicurezza non si lascia un file sbagliato.
                blob.DeleteIfExists(DeleteSnapshotsOption.IncludeSnapshots);
                throw new IOException($"Verifica del caricamento fallita per il file {file.ID}: attesi {attesi} byte, scritti {scritti}.");
            }
            cache[file.ID] = (scritti, DateTime.UtcNow + DurataCache);
            return scritti;
        }
        catch (RequestFailedException ex)
        {
            // Un caricamento interrotto non crea il blob: i blocchi non confermati spariscono da soli.
            Tracing.Tracer.LogError(new Exception($"Caricamento del file {file.ID} su Blob ({container.Name}) fallito", ex));
            throw new UserFriendlyException(MessaggioNonRaggiungibile, ex);
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is RequestFailedException or HttpRequestException or TaskCanceledException))
        {
            Tracing.Tracer.LogError(new Exception($"Caricamento del file {file.ID} su Blob ({container.Name}) fallito", ex));
            throw new UserFriendlyException(MessaggioNonRaggiungibile, ex);
        }
    }

    public void Elimina(RiferimentoFile file)
    {
        var nome = NomeBlob(file);
        container.GetBlobClient(nome).DeleteIfExists(DeleteSnapshotsOption.IncludeSnapshots);
        cache[file.ID] = (null, DateTime.UtcNow + DurataCache);

        // Con il versioning restano le versioni precedenti: la purga deve togliere anche quelle (GDPR art. 17).
        try
        {
            foreach (var versione in container.GetBlobs(BlobTraits.None, BlobStates.Version, nome, CancellationToken.None))
            {
                if (versione.Name == nome && versione.VersionId is not null)
                {
                    container.GetBlobClient(nome).WithVersion(versione.VersionId).DeleteIfExists();
                }
            }
        }
        catch (RequestFailedException ex) when (ex.Status is 400 or 403 or 501)
        {
            // Account senza versioning (o emulatore che non le gestisce): non ci sono versioni da togliere.
            Tracing.Tracer.LogText($"Versioni del file {file.ID} non elencabili: {ex.ErrorCode}");
        }
    }

    public void Rinomina(RiferimentoFile da, RiferimentoFile a)
    {
        var blob = Blob(a);
        try
        {
            blob.SetMetadata(Metadati(a));
            blob.SetHttpHeaders(new BlobHttpHeaders { ContentType = TipoContenuto(a.FileName) });
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Il file non c'è: come su disco, la rinomina cambia solo il record.
        }
    }

    public bool StessoFile(RiferimentoFile a, RiferimentoFile b) => a.ID == b.ID;

    /// <summary>
    /// Nome del file e cartella come metadati. I metadati sono intestazioni HTTP e accettano solo ASCII:
    /// i valori sono codificati come negli URL (Uri.UnescapeDataString per rileggerli).
    /// </summary>
    public static IDictionary<string, string> Metadati(RiferimentoFile file) => new Dictionary<string, string>
    {
        [MetadatoNomeFile] = Uri.EscapeDataString(file.FileName ?? string.Empty),
        [MetadatoCartella] = Uri.EscapeDataString(file.Folder ?? string.Empty),
    };

    private static readonly Dictionary<string, string> TipiContenuto = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".rtf"] = "application/rtf",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".zip"] = "application/zip",
        [".p7m"] = "application/pkcs7-mime",
        [".eml"] = "message/rfc822",
        [".msg"] = "application/vnd.ms-outlook",
    };

    public static string TipoContenuto(string? nomeFile)
        => TipiContenuto.TryGetValue(Path.GetExtension(nomeFile ?? string.Empty), out var tipo) ? tipo : "application/octet-stream";
}
