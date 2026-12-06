#nullable enable

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using FileSystemData.Archivi;
using FileSystemData.BusinessObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FileSystemData.Archivi;

/// <summary>
/// Copia dei file esistenti dal disco a Azure Blob, con la verifica contro i record.
///
/// <para>Ogni <see cref="FileSystemStoreObject"/> con un file sul disco diventa il blob con nome uguale
/// all'ID, i metadati e l'MD5 del contenuto: rilanciando, i blob uguali (dimensione e MD5) non si
/// ricopiano. Il disco non si tocca mai: resta la copia di partenza.</para>
///
/// <para>Il rapporto elenca i record senza file, i file senza record, i record di file non collegati a
/// nessun documento (orfani), le dimensioni diverse, i file trovati in un percorso diverso
/// da quello atteso e i blob senza record. Gli orfani si copiano comunque: la copia non perde niente.
/// Solo con la pulizia esplicita si cancellano i record orfani (con il loro blob) e i blob senza record
/// elencati nel rapporto.</para>
/// </summary>
public static class CopiaArchivio
{
    public enum Categoria
    {
        RecordSenzaFile,
        FileSenzaRecord,
        RecordOrfano,
        DimensioneDiversa,
        PercorsoDiverso,
        BlobSenzaRecord,
        Errore,
    }

    public sealed record RecordFile(Guid ID, string? Folder, string? FileName, long Size)
    {
        public RiferimentoFile Riferimento => new(ID, Folder, FileName);
    }

    public sealed record FileSuDisco(Guid? ID, string Percorso, long Dimensione);

    public sealed record Segnalazione(
        Categoria Categoria,
        Guid? ID,
        string? Cartella,
        string? NomeFile,
        long? DimensioneRecord,
        long? DimensioneFile,
        string? Percorso,
        string? Nota = null);

    public sealed record DaCopiare(RecordFile Record, string Percorso, long Dimensione);

    public sealed class Analisi
    {
        public int Record { get; init; }
        public int File { get; init; }
        public int Blob { get; init; }
        public List<DaCopiare> DaCopiare { get; } = new();
        public List<Segnalazione> Segnalazioni { get; } = new();
        public HashSet<Guid> RecordOrfani { get; } = new();
        public List<string> BlobSenzaRecord { get; } = new();
    }

    public sealed class Opzioni
    {
        /// <summary>Cancella i record orfani (con il loro blob) e i blob senza record.</summary>
        public bool Pulisci { get; init; }

        /// <summary>Solo l'analisi e il rapporto: niente copia né pulizia (il container può mancare).</summary>
        public bool SoloRapporto { get; init; }

        /// <summary>Caricamenti in parallelo.</summary>
        public int Paralleli { get; init; } = 8;

        /// <summary>
        /// La pulizia si rifiuta se gli elementi da cancellare superano questa quota dei record (e almeno
        /// <see cref="MinimoSoglia"/>): troppi orfani vogliono dire database o container sbagliati.
        /// </summary>
        public double SogliaPulizia { get; init; } = 0.2;

        public int MinimoSoglia { get; init; } = 20;

        public Action<string>? Log { get; init; }
    }

    public sealed class Esito
    {
        public required Analisi Analisi { get; init; }
        public bool SoloRapporto { get; init; }
        public int Copiati;
        public int Uguali;
        public int MetadatiAggiornati;
        public long ByteCopiati;
        public ConcurrentQueue<Segnalazione> Errori { get; } = new();
        public int RecordEliminati { get; set; }
        public int BlobEliminati { get; set; }
        public string? PuliziaRifiutata { get; set; }

        public IEnumerable<Segnalazione> Segnalazioni => Analisi.Segnalazioni.Concat(Errori);
    }

    // ---------------------------------------------------------------- analisi

    /// <summary>
    /// Confronta record, file sul disco e blob già nel container. Non fa I/O: il percorso atteso di un
    /// record è <c>{radice}/{Folder}/{ID}{estensione}</c> o, per i file salvati prima della 26.1.2,
    /// <c>{radice}/{Folder}/{ID}-{FileName}</c> (<see cref="ArchivioDisco.PercorsiAmmessi"/>).
    /// </summary>
    public static Analisi Analizza(
        IReadOnlyCollection<RecordFile> records,
        IReadOnlySet<Guid> collegati,
        IReadOnlyCollection<FileSuDisco> files,
        string radice,
        IReadOnlyCollection<string> blobs)
    {
        var analisi = new Analisi { Record = records.Count, File = files.Count, Blob = blobs.Count };
        var perId = files.Where(f => f.ID is not null).ToLookup(f => f.ID!.Value);
        var usati = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idRecord = new HashSet<Guid>();

        foreach (var record in records)
        {
            idRecord.Add(record.ID);
            var ammessi = string.IsNullOrEmpty(record.FileName)
                ? new List<string>()
                : ArchivioDisco.PercorsiAmmessi(radice, new RiferimentoFile(record.ID, record.Folder, record.FileName)).Select(Path.GetFullPath).ToList();
            var atteso = ammessi.FirstOrDefault();
            var candidati = perId[record.ID].ToList();
            var file = ammessi
                .Select(p => candidati.FirstOrDefault(f => string.Equals(Path.GetFullPath(f.Percorso), p, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(f => f is not null)
                ?? candidati.FirstOrDefault();
            var alPostoGiusto = file is not null && ammessi.Contains(Path.GetFullPath(file.Percorso), StringComparer.OrdinalIgnoreCase);
            if (!collegati.Contains(record.ID))
            {
                analisi.RecordOrfani.Add(record.ID);
                analisi.Segnalazioni.Add(Voce(Categoria.RecordOrfano, record, file));
            }
            if (file is null)
            {
                analisi.Segnalazioni.Add(Voce(Categoria.RecordSenzaFile, record, null, atteso));
                continue;
            }

            usati.Add(file.Percorso);
            analisi.DaCopiare.Add(new DaCopiare(record, file.Percorso, file.Dimensione));
            if (!alPostoGiusto)
            {
                analisi.Segnalazioni.Add(Voce(Categoria.PercorsoDiverso, record, file, nota: atteso is null ? "il record non ha nome" : $"atteso {atteso}"));
            }
            if (file.Dimensione != record.Size)
            {
                analisi.Segnalazioni.Add(Voce(Categoria.DimensioneDiversa, record, file));
            }
        }

        foreach (var file in files.Where(f => !usati.Contains(f.Percorso)))
        {
            analisi.Segnalazioni.Add(new Segnalazione(Categoria.FileSenzaRecord, file.ID, null, Path.GetFileName(file.Percorso), null, file.Dimensione, file.Percorso,
                file.ID is null ? "il nome non inizia con un ID" : idRecord.Contains(file.ID.Value) ? "il record usa un altro file" : null));
        }

        foreach (var nome in blobs)
        {
            if (!Guid.TryParseExact(nome, "D", out var id) || !idRecord.Contains(id))
            {
                analisi.BlobSenzaRecord.Add(nome);
                analisi.Segnalazioni.Add(new Segnalazione(Categoria.BlobSenzaRecord, Guid.TryParseExact(nome, "D", out var g) ? g : null, null, null, null, null, nome));
            }
        }
        return analisi;
    }

    private static Segnalazione Voce(Categoria categoria, RecordFile record, FileSuDisco? file, string? percorso = null, string? nota = null)
        => new(categoria, record.ID, record.Folder, record.FileName, record.Size, file?.Dimensione, file?.Percorso ?? percorso, nota);

    // ---------------------------------------------------------------- lettura

    public static List<RecordFile> LeggiRecord(DbContext db)
        => db.Set<FileSystemStoreObject>().IgnoreQueryFilters().AsNoTracking()
            .Select(f => new { f.ID, f.Folder, f.FileName, f.Size })
            .AsEnumerable()
            .Select(f => new RecordFile(f.ID, f.Folder, f.FileName, f.Size))
            .ToList();

    /// <summary>
    /// Gli ID dei file a cui punta almeno un'entità del modello (tutte le chiavi esterne verso
    /// FileSystemStoreObject, compresi i documenti nel cestino).
    /// </summary>
    public static HashSet<Guid> RecordCollegati(DbContext db, Action<string>? log = null)
    {
        var collegati = new HashSet<Guid>();
        foreach (var entita in db.Model.GetEntityTypes())
        {
            foreach (var fk in entita.GetDeclaredForeignKeys())
            {
                if (!typeof(FileSystemStoreObject).IsAssignableFrom(fk.PrincipalEntityType.ClrType) || fk.Properties.Count != 1)
                {
                    continue;
                }
                var proprieta = fk.Properties[0];
                var chiavi = ChiaviCollegate(db, entita, proprieta).ToList();
                collegati.UnionWith(chiavi);
                log?.Invoke($"  {entita.ShortName()}.{proprieta.Name}: {chiavi.Count}");
            }
        }
        return collegati;
    }

    private static IEnumerable<Guid> ChiaviCollegate(DbContext db, IEntityType entita, IProperty proprieta)
    {
        if (entita.HasSharedClrType)
        {
            return db.Set<Dictionary<string, object>>(entita.Name).IgnoreQueryFilters()
                .Select(e => EF.Property<Guid?>(e, proprieta.Name))
                .Where(g => g != null).Select(g => g!.Value).Distinct().ToList();
        }
        var metodo = typeof(CopiaArchivio).GetMethod(
            proprieta.ClrType == typeof(Guid) ? nameof(Chiavi) : nameof(ChiaviNullabili),
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        return (List<Guid>)metodo.MakeGenericMethod(entita.ClrType).Invoke(null, new object[] { db, proprieta.Name })!;
    }

    private static List<Guid> Chiavi<T>(DbContext db, string proprieta) where T : class
        => db.Set<T>().IgnoreQueryFilters().Select(e => EF.Property<Guid>(e, proprieta)).Distinct().ToList();

    private static List<Guid> ChiaviNullabili<T>(DbContext db, string proprieta) where T : class
        => db.Set<T>().IgnoreQueryFilters().Select(e => EF.Property<Guid?>(e, proprieta))
            .Where(g => g != null).Select(g => g!.Value).Distinct().ToList();

    /// <summary>I file sotto la radice; l'ID è il GUID all'inizio del nome (<c>{ID}.pdf</c>, <c>{ID}</c> o <c>{ID}-{nome}</c>).</summary>
    public static List<FileSuDisco> LeggiFile(string radice)
    {
        var opzioni = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        return new DirectoryInfo(radice).EnumerateFiles("*", opzioni)
            .Select(f => new FileSuDisco(IdDalNome(f.Name), f.FullName, f.Length))
            .ToList();
    }

    /// <summary>
    /// Il GUID all'inizio del nome, se dopo c'è la fine, un punto (<c>{ID}{estensione}</c>) o un trattino
    /// seguito da altro (<c>{ID}-{nome}</c>, nome delle versioni precedenti).
    /// </summary>
    public static Guid? IdDalNome(string nome)
    {
        if (nome.Length < 36 || !Guid.TryParseExact(nome.AsSpan(0, 36), "D", out var id))
        {
            return null;
        }
        return nome.Length == 36 || nome[36] == '.' || (nome[36] == '-' && nome.Length > 37) ? id : null;
    }

    public static List<string> LeggiBlob(BlobContainerClient container)
        => container.GetBlobs(BlobTraits.None, BlobStates.None, null, CancellationToken.None).Select(b => b.Name).ToList();

    // ---------------------------------------------------------------- esecuzione

    /// <summary>Analisi, copia e (con <see cref="Opzioni.Pulisci"/>) pulizia.</summary>
    public static Esito Esegui(DbContext db, string radice, BlobContainerClient? container, Opzioni opzioni)
    {
        var log = opzioni.Log ?? (_ => { });
        log($"Lettura dei record dei file e dei collegamenti dei documenti...");
        var records = LeggiRecord(db);
        var collegati = RecordCollegati(db, log);
        log($"File collegati a documenti: {collegati.Count}.");
        log($"Lettura dei file in {radice}...");
        var files = LeggiFile(radice);
        if (!opzioni.SoloRapporto)
        {
            ArgumentNullException.ThrowIfNull(container);
            container.CreateIfNotExists();
        }
        var blobs = new List<string>();
        if (container is not null && container.Exists().Value)
        {
            log($"Lettura dei blob nel container {container.Name}...");
            blobs = LeggiBlob(container);
        }

        var analisi = Analizza(records, collegati, files, radice, blobs);
        log($"{analisi.Record} record, {analisi.File} file su disco, {analisi.Blob} blob già presenti: {analisi.DaCopiare.Count} file da verificare o copiare.");

        if (opzioni.SoloRapporto)
        {
            return new Esito { Analisi = analisi, SoloRapporto = true };
        }
        var esito = Copia(analisi, container!, opzioni);
        if (opzioni.Pulisci)
        {
            Pulisci(db, container!, esito, opzioni);
        }
        return esito;
    }

    /// <summary>Copia i file dell'analisi: i blob uguali (dimensione e MD5) restano, gli altri si caricano.</summary>
    public static Esito Copia(Analisi analisi, BlobContainerClient container, Opzioni opzioni)
    {
        var log = opzioni.Log ?? (_ => { });
        var esito = new Esito { Analisi = analisi };
        var fatti = 0;
        Parallel.ForEach(analisi.DaCopiare, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, opzioni.Paralleli) }, voce =>
        {
            try
            {
                CopiaFile(voce, container, esito);
            }
            catch (Exception ex)
            {
                // Un file che non si copia non ferma gli altri: va nel rapporto e blocca la pulizia.
                esito.Errori.Enqueue(new Segnalazione(Categoria.Errore, voce.Record.ID, voce.Record.Folder, voce.Record.FileName,
                    voce.Record.Size, voce.Dimensione, voce.Percorso, ex.Message.Split('\n')[0].Trim()));
            }
            var n = Interlocked.Increment(ref fatti);
            if (n % 500 == 0)
            {
                log($"  {n}/{analisi.DaCopiare.Count}");
            }
        });
        log($"Copiati {esito.Copiati} ({esito.ByteCopiati:N0} byte), già uguali {esito.Uguali}, metadati aggiornati {esito.MetadatiAggiornati}, errori {esito.Errori.Count}.");
        return esito;
    }

    private static void CopiaFile(DaCopiare voce, BlobContainerClient container, Esito esito)
    {
        var rif = voce.Record.Riferimento;
        var blob = container.GetBlobClient(ArchivioBlob.NomeBlob(rif));
        var metadati = ArchivioBlob.Metadati(rif);
        var tipo = ArchivioBlob.TipoContenuto(rif.FileName);

        byte[] md5;
        using (var lettura = File.OpenRead(voce.Percorso))
        {
            md5 = MD5.HashData(lettura);
        }

        BlobProperties? esistente = null;
        try
        {
            esistente = blob.GetProperties().Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
        }

        if (esistente is not null && esistente.ContentLength == voce.Dimensione && esistente.ContentHash is { } hash && hash.AsSpan().SequenceEqual(md5))
        {
            if (!StessiMetadati(esistente.Metadata, metadati) || esistente.ContentType != tipo)
            {
                blob.SetMetadata(metadati);
                blob.SetHttpHeaders(new BlobHttpHeaders { ContentType = tipo, ContentHash = md5 });
                Interlocked.Increment(ref esito.MetadatiAggiornati);
            }
            else
            {
                Interlocked.Increment(ref esito.Uguali);
            }
            return;
        }

        using (var lettura = File.OpenRead(voce.Percorso))
        {
            blob.Upload(lettura, new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = tipo, ContentHash = md5 },
                Metadata = metadati,
                TransferValidation = new UploadTransferValidationOptions { ChecksumAlgorithm = StorageChecksumAlgorithm.MD5 },
            });
        }
        var scritti = blob.GetProperties().Value;
        if (scritti.ContentLength != voce.Dimensione || scritti.ContentHash is null || !scritti.ContentHash.AsSpan().SequenceEqual(md5))
        {
            throw new IOException($"verifica fallita: attesi {voce.Dimensione} byte, nel blob {scritti.ContentLength}");
        }
        Interlocked.Increment(ref esito.Copiati);
        Interlocked.Add(ref esito.ByteCopiati, voce.Dimensione);
    }

    private static bool StessiMetadati(IDictionary<string, string> a, IDictionary<string, string> b)
        => a.Count == b.Count && b.All(v => a.TryGetValue(v.Key, out var x) && x == v.Value);

    // ---------------------------------------------------------------- pulizia

    /// <summary>
    /// Cancella i record orfani dell'analisi che sono ancora orfani (ricontrollati nella transazione), i
    /// loro blob con le versioni, e i blob senza record. Niente altro: il disco non si tocca.
    /// </summary>
    public static void Pulisci(DbContext db, BlobContainerClient container, Esito esito, Opzioni opzioni)
    {
        var log = opzioni.Log ?? (_ => { });
        var analisi = esito.Analisi;
        var daCancellare = analisi.RecordOrfani.Count + analisi.BlobSenzaRecord.Count;
        var soglia = Math.Max(opzioni.MinimoSoglia, (int)(analisi.Record * opzioni.SogliaPulizia));
        if (!esito.Errori.IsEmpty)
        {
            esito.PuliziaRifiutata = $"{esito.Errori.Count} errori di copia: prima vanno risolti, poi si rilancia.";
        }
        else if (daCancellare > soglia)
        {
            esito.PuliziaRifiutata = $"{daCancellare} elementi da cancellare su {analisi.Record} record, oltre la soglia di {soglia}: controlla database e container.";
        }
        if (esito.PuliziaRifiutata is not null)
        {
            log("Pulizia rifiutata: " + esito.PuliziaRifiutata);
            return;
        }

        var eliminati = PulisciRecord(db, analisi.RecordOrfani);
        esito.RecordEliminati = eliminati.Count;
        esito.BlobEliminati = PulisciBlob(container, eliminati.Select(id => id.ToString()).Concat(analisi.BlobSenzaRecord));
        log($"Pulizia: eliminati {esito.RecordEliminati} record orfani e {esito.BlobEliminati} blob.");
    }

    /// <summary>Elimina i record ancora orfani tra quelli indicati e restituisce quelli eliminati.</summary>
    public static List<Guid> PulisciRecord(DbContext db, IEnumerable<Guid> orfani)
    {
        using var transazione = db.Database.BeginTransaction();
        var collegati = RecordCollegati(db);
        var daEliminare = orfani.Where(id => !collegati.Contains(id)).ToList();
        foreach (var blocco in daEliminare.Chunk(500))
        {
            db.Set<FileSystemStoreObject>().IgnoreQueryFilters().Where(f => blocco.Contains(f.ID)).ExecuteDelete();
        }
        transazione.Commit();
        return daEliminare;
    }

    /// <summary>Elimina i blob indicati, con snapshot e versioni.</summary>
    public static int PulisciBlob(BlobContainerClient container, IEnumerable<string> nomi)
    {
        var archivio = new ArchivioBlob(container);
        var eliminati = 0;
        foreach (var nome in nomi.Distinct())
        {
            if (Guid.TryParseExact(nome, "D", out var id))
            {
                var esisteva = container.GetBlobClient(nome).Exists().Value;
                archivio.Elimina(new RiferimentoFile(id, null, null));
                if (esisteva) eliminati++;
            }
            else if (container.DeleteBlobIfExists(nome, DeleteSnapshotsOption.IncludeSnapshots).Value)
            {
                eliminati++;
            }
        }
        return eliminati;
    }

    // ---------------------------------------------------------------- rapporto

    public static string Riepilogo(Esito esito)
    {
        var testo = new StringBuilder();
        var a = esito.Analisi;
        testo.AppendLine($"Record dei file: {a.Record}; file sul disco: {a.File}; blob trovati all'inizio: {a.Blob}.");
        testo.AppendLine(esito.SoloRapporto
            ? $"Copia non eseguita (solo rapporto): {a.DaCopiare.Count} file da copiare ({a.DaCopiare.Sum(d => d.Dimensione):N0} byte)."
            : $"Copia: {esito.Copiati} copiati ({esito.ByteCopiati:N0} byte), {esito.Uguali} già uguali, {esito.MetadatiAggiornati} con i metadati aggiornati.");
        foreach (var gruppo in esito.Segnalazioni.GroupBy(s => s.Categoria).OrderBy(g => g.Key))
        {
            var byte_ = gruppo.Sum(s => s.DimensioneFile ?? s.DimensioneRecord ?? 0);
            testo.AppendLine($"  {Descrizione(gruppo.Key)}: {gruppo.Count()} ({byte_:N0} byte)");
        }
        if (esito.PuliziaRifiutata is not null)
        {
            testo.AppendLine($"Pulizia rifiutata: {esito.PuliziaRifiutata}");
        }
        else if (esito.RecordEliminati + esito.BlobEliminati > 0)
        {
            testo.AppendLine($"Pulizia: {esito.RecordEliminati} record orfani e {esito.BlobEliminati} blob eliminati.");
        }
        return testo.ToString();
    }

    public static string Descrizione(Categoria categoria) => categoria switch
    {
        Categoria.RecordSenzaFile => "Record senza file",
        Categoria.FileSenzaRecord => "File senza record",
        Categoria.RecordOrfano => "Record orfani (nessun documento)",
        Categoria.DimensioneDiversa => "Dimensione diversa dal record",
        Categoria.PercorsoDiverso => "File in un percorso diverso",
        Categoria.BlobSenzaRecord => "Blob senza record",
        Categoria.Errore => "Errori di copia",
        _ => categoria.ToString(),
    };

    /// <summary>Il rapporto in CSV (separatore ';', UTF-8 con BOM per Excel), una riga per segnalazione.</summary>
    public static void ScriviRapporto(Esito esito, string percorso)
    {
        using var scrittore = new StreamWriter(percorso, false, new UTF8Encoding(true));
        scrittore.WriteLine("Categoria;ID;Cartella;NomeFile;DimensioneRecord;DimensioneFile;Percorso;Nota");
        foreach (var s in esito.Segnalazioni.OrderBy(s => s.Categoria).ThenBy(s => s.Percorso, StringComparer.OrdinalIgnoreCase))
        {
            scrittore.WriteLine(string.Join(';',
                Csv(Descrizione(s.Categoria)), s.ID?.ToString() ?? string.Empty, Csv(s.Cartella), Csv(s.NomeFile),
                s.DimensioneRecord?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                s.DimensioneFile?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                Csv(s.Percorso), Csv(s.Nota)));
        }
    }

    private static string Csv(string? valore)
        => string.IsNullOrEmpty(valore) ? string.Empty
            : valore.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + valore.Replace("\"", "\"\"") + "\"" : valore;
}
