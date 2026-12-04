#nullable enable

using Azure.Core;
using Azure.Identity;
using Azure.Storage.Blobs;
using FileSystemData;
using FileSystemData.Archivi;
using Microsoft.Extensions.Configuration;

namespace FileSystemData.Archivi;

/// <summary>
/// Sceglie dove stanno i file dalla configurazione:
/// <code>
/// "FileSystemStore": { "Location": "C:\\FileData" },       // provider Disco
/// "FileStorage": {
///   "Provider": "Disco" | "Blob",                          // senza chiave: Disco
///   "Blob": {
///     "ServiceUri": "https://account.blob.core.windows.net", // su Azure: identità gestita, niente chiavi
///     "ConnectionString": "UseDevelopmentStorage=true",      // in locale: Azurite (vince su ServiceUri)
///     "Container": "documenti"
///   }
/// }
/// </code>
/// </summary>
public static class ArchivioFile
{
    public const string ChiaveProvider = "FileStorage:Provider";
    public const string Disco = "Disco";
    public const string Blob = "Blob";
    public const string ContainerPredefinito = "documenti";

    public static string Leggi(IConfiguration configuration) => configuration[ChiaveProvider] is { Length: > 0 } p ? p : Disco;

    public static bool IsBlob(IConfiguration configuration) => string.Equals(Leggi(configuration), Blob, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Imposta l'archivio di <see cref="FileSystemDataModule"/> (statico, come la cartella dei file).
    /// Da chiamare all'avvio, prima di qualunque accesso ai file.
    /// </summary>
    public static IArchivioFile Configura(IConfiguration configuration)
    {
        // La cartella su disco resta configurabile anche con Blob: serve alla copia dal disco (CopiaArchivio).
        var cartella = configuration["FileSystemStore:Location"];
        if (!string.IsNullOrEmpty(cartella))
        {
            FileSystemDataModule.FileSystemStoreLocation = cartella;
        }

        var provider = Leggi(configuration);
        IArchivioFile archivio;
        if (string.Equals(provider, Blob, StringComparison.OrdinalIgnoreCase))
        {
            archivio = new ArchivioBlob(CreaContainer(configuration));
        }
        else if (string.Equals(provider, Disco, StringComparison.OrdinalIgnoreCase))
        {
            archivio = FileSystemDataModule.CreaArchivioDisco();
        }
        else
        {
            throw new InvalidOperationException($"{ChiaveProvider} = '{provider}' non valido: Disco o Blob.");
        }

        FileSystemDataModule.Archivio = archivio;
        return archivio;
    }

    public static BlobContainerClient CreaContainer(IConfiguration configuration)
    {
        var sezione = configuration.GetSection("FileStorage:Blob");
        var nomeContainer = sezione["Container"] is { Length: > 0 } c ? c : ContainerPredefinito;

        // Pochi tentativi e brevi: con l'archivio irraggiungibile l'utente deve avere una risposta,
        // non aspettare minuti.
        var opzioni = new BlobClientOptions
        {
            Retry = { MaxRetries = 2, Mode = RetryMode.Exponential, Delay = TimeSpan.FromMilliseconds(500), NetworkTimeout = TimeSpan.FromSeconds(30) },
        };

        BlobServiceClient servizio;
        if (sezione["ConnectionString"] is { Length: > 0 } connectionString)
        {
            servizio = new BlobServiceClient(connectionString, opzioni);
        }
        else if (sezione["ServiceUri"] is { Length: > 0 } uri)
        {
            // Identità gestita su Azure; in sviluppo anche l'accesso di Azure CLI o Visual Studio.
            servizio = new BlobServiceClient(new Uri(uri), new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ExcludeInteractiveBrowserCredential = true,
            }), opzioni);
        }
        else
        {
            throw new InvalidOperationException("FileStorage:Provider = Blob richiede FileStorage:Blob:ServiceUri (Azure) o FileStorage:Blob:ConnectionString (Azurite).");
        }

        // Il container si crea al primo caricamento (ArchivioBlob.Salva): se l'archivio non risponde
        // l'avvio non si blocca.
        var container = servizio.GetBlobContainerClient(nomeContainer);
        return container;
    }
}
