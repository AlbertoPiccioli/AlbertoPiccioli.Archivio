#nullable enable

using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using FileSystemData.Archivi;
using static FileSystemData.Archivi.CopiaArchivio;

namespace AlbertoPiccioli.Archivio.Tests;

/// <summary>
/// Lo strumento di copia disco → Blob: l'analisi senza I/O, la lettura del disco e la copia e la
/// pulizia dei blob su Azurite. La parte sul database (collegamenti e cancellazione dei record orfani) si
/// prova sui database veri: vedi docs/analisi/2026-12-02-file-blob-cestino.md.
/// </summary>
public sealed class CopiaArchivioAnalisiTests
{
    private const string Radice = @"C:\FileData";

    private static RecordFile NuovoRecord(string cartella = "azienda", string nome = "doc.pdf", long dimensione = 10)
        => new(Guid.NewGuid(), cartella, nome, dimensione);

    private static FileSuDisco FileDi(RecordFile r, long? dimensione = null, string? cartella = null)
        => new(r.ID, Path.Combine(Radice, cartella ?? r.Folder!, $"{r.ID}-{r.FileName}"), dimensione ?? r.Size);

    private static Analisi Analizza(IEnumerable<RecordFile> records, IEnumerable<Guid> collegati, IEnumerable<FileSuDisco> files, params string[] blobs)
        => CopiaArchivio.Analizza(records.ToList(), collegati.ToHashSet(), files.ToList(), Radice, blobs);

    [Fact]
    public void File_col_nome_ID_estensione_si_copia_senza_segnalazioni()
    {
        var r = NuovoRecord(nome: "Verbale – firmato.PDF");
        var file = new FileSuDisco(r.ID, Path.Combine(Radice, "azienda", $"{r.ID}.pdf"), r.Size);

        var analisi = Analizza(new[] { r }, new[] { r.ID }, new[] { file });

        Assert.Equal(file.Percorso, Assert.Single(analisi.DaCopiare).Percorso);
        Assert.Empty(analisi.Segnalazioni);
    }

    [Fact]
    public void Record_collegato_con_il_suo_file_si_copia_senza_segnalazioni()
    {
        var r = NuovoRecord();

        var analisi = Analizza(new[] { r }, new[] { r.ID }, new[] { FileDi(r) });

        var voce = Assert.Single(analisi.DaCopiare);
        Assert.Equal(r.ID, voce.Record.ID);
        Assert.Empty(analisi.Segnalazioni);
    }

    [Fact]
    public void Record_non_collegato_e_orfano_ma_si_copia_lo_stesso()
    {
        var r = NuovoRecord();

        var analisi = Analizza(new[] { r }, Array.Empty<Guid>(), new[] { FileDi(r) });

        Assert.Single(analisi.DaCopiare);
        Assert.Contains(r.ID, analisi.RecordOrfani);
        Assert.Equal(Categoria.RecordOrfano, Assert.Single(analisi.Segnalazioni).Categoria);
    }

    [Fact]
    public void Record_senza_file_e_file_senza_record_si_segnalano()
    {
        var senzaFile = NuovoRecord();
        var estraneo = new FileSuDisco(Guid.NewGuid(), Path.Combine(Radice, "x", $"{Guid.NewGuid()}-vecchio.pdf"), 5);
        var senzaId = new FileSuDisco(null, Path.Combine(Radice, "leggimi.txt"), 3);

        var analisi = Analizza(new[] { senzaFile }, new[] { senzaFile.ID }, new[] { estraneo, senzaId });

        Assert.Empty(analisi.DaCopiare);
        Assert.Contains(analisi.Segnalazioni, s => s.Categoria == Categoria.RecordSenzaFile && s.ID == senzaFile.ID);
        Assert.Equal(2, analisi.Segnalazioni.Count(s => s.Categoria == Categoria.FileSenzaRecord));
    }

    [Fact]
    public void Dimensione_diversa_dal_record_si_segnala_e_si_copia_il_file()
    {
        var r = NuovoRecord(dimensione: 10);

        var analisi = Analizza(new[] { r }, new[] { r.ID }, new[] { FileDi(r, dimensione: 12) });

        Assert.Equal(12, Assert.Single(analisi.DaCopiare).Dimensione);
        var s = Assert.Single(analisi.Segnalazioni);
        Assert.Equal(Categoria.DimensioneDiversa, s.Categoria);
        Assert.Equal(10, s.DimensioneRecord);
        Assert.Equal(12, s.DimensioneFile);
    }

    [Fact]
    public void File_con_lo_stesso_ID_in_un_altra_cartella_si_usa_e_si_segnala()
    {
        var r = NuovoRecord(cartella: "azienda");

        var analisi = Analizza(new[] { r }, new[] { r.ID }, new[] { FileDi(r, cartella: "spostati") });

        Assert.Single(analisi.DaCopiare);
        Assert.Equal(Categoria.PercorsoDiverso, Assert.Single(analisi.Segnalazioni).Categoria);
    }

    [Fact]
    public void Con_due_file_dello_stesso_ID_si_usa_quello_atteso_e_l_altro_resta_senza_record()
    {
        var r = NuovoRecord();
        var atteso = FileDi(r);
        var copia = FileDi(r, cartella: "copia");

        var analisi = Analizza(new[] { r }, new[] { r.ID }, new[] { copia, atteso });

        Assert.Equal(atteso.Percorso, Assert.Single(analisi.DaCopiare).Percorso);
        var s = Assert.Single(analisi.Segnalazioni);
        Assert.Equal(Categoria.FileSenzaRecord, s.Categoria);
        Assert.Equal(copia.Percorso, s.Percorso);
    }

    [Fact]
    public void Blob_senza_record_si_segnalano_quelli_dei_record_no()
    {
        var r = NuovoRecord();
        var estraneo = Guid.NewGuid().ToString();

        var analisi = Analizza(new[] { r }, new[] { r.ID }, new[] { FileDi(r) }, r.ID.ToString(), estraneo, "non-un-id.txt");

        Assert.Equal(new[] { estraneo, "non-un-id.txt" }, analisi.BlobSenzaRecord);
        Assert.Equal(2, analisi.Segnalazioni.Count(s => s.Categoria == Categoria.BlobSenzaRecord));
    }

    [Theory]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301-doc.pdf", true)]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301.pdf", true)]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301", true)]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301x.pdf", false)]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301-", false)]
    [InlineData("documento.pdf", false)]
    public void IdDalNome_riconosce_ID_estensione_e_ID_trattino_nome(string nome, bool riconosciuto)
        => Assert.Equal(riconosciuto, CopiaArchivio.IdDalNome(nome) is not null);

    [Fact]
    public void LeggiFile_trova_i_file_nelle_sottocartelle_con_ID_e_dimensione()
    {
        var radice = Path.Combine(Path.GetTempPath(), "copia-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var id = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(radice, "a", "b"));
            File.WriteAllText(Path.Combine(radice, "a", "b", $"{id}-doc.pdf"), "12345");
            File.WriteAllText(Path.Combine(radice, "altro.txt"), "1");

            var files = CopiaArchivio.LeggiFile(radice);

            Assert.Equal(2, files.Count);
            var doc = Assert.Single(files, f => f.ID == id);
            Assert.Equal(5, doc.Dimensione);
        }
        finally
        {
            Directory.Delete(radice, recursive: true);
        }
    }

    [Fact]
    public void Pulizia_rifiutata_oltre_la_soglia_senza_toccare_niente()
    {
        var records = Enumerable.Range(0, 30).Select(_ => NuovoRecord()).ToList();
        var analisi = Analizza(records, Array.Empty<Guid>(), records.Select(r => FileDi(r)));
        var esito = new Esito { Analisi = analisi };

        // Database e container non servono: il rifiuto viene prima.
        CopiaArchivio.Pulisci(null!, null!, esito, new Opzioni { Pulisci = true });

        Assert.NotNull(esito.PuliziaRifiutata);
        Assert.Equal(0, esito.RecordEliminati);
    }

    [Fact]
    public void Pulizia_rifiutata_con_errori_di_copia()
    {
        var r = NuovoRecord();
        var esito = new Esito { Analisi = Analizza(new[] { r }, Array.Empty<Guid>(), new[] { FileDi(r) }) };
        esito.Errori.Enqueue(new Segnalazione(Categoria.Errore, r.ID, null, null, null, null, null, "rete"));

        CopiaArchivio.Pulisci(null!, null!, esito, new Opzioni { Pulisci = true });

        Assert.Contains("errori di copia", esito.PuliziaRifiutata);
    }

    [Fact]
    public void Rapporto_CSV_ha_una_riga_per_segnalazione_con_la_categoria()
    {
        var orfano = NuovoRecord(nome: "con;punto e virgola.pdf");
        var esito = new Esito { Analisi = Analizza(new[] { orfano }, Array.Empty<Guid>(), new[] { FileDi(orfano) }) };
        var percorso = Path.GetTempFileName();
        try
        {
            CopiaArchivio.ScriviRapporto(esito, percorso);

            var righe = File.ReadAllLines(percorso, Encoding.UTF8);
            Assert.Equal(2, righe.Length);
            Assert.StartsWith("Categoria;ID;", righe[0].TrimStart('\uFEFF'));
            Assert.StartsWith($"Record orfani (nessun documento);{orfano.ID};azienda;\"con;punto e virgola.pdf\";10;10;", righe[1]);
            Assert.Contains("Record orfani (nessun documento): 1", CopiaArchivio.Riepilogo(esito));
        }
        finally
        {
            File.Delete(percorso);
        }
    }
}

[Collection("Archivio dei file")]
public sealed class CopiaArchivioBlobTests : IDisposable
{
    private readonly string radice = Path.Combine(Path.GetTempPath(), "copia-blob-" + Guid.NewGuid().ToString("N"));
    private readonly BlobContainerClient container = new("UseDevelopmentStorage=true", "copia-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(radice)) Directory.Delete(radice, recursive: true);
        try { container.DeleteIfExists(); } catch { /* Azurite spento: niente da pulire */ }
    }

    private RecordFile Scrivi(string cartella, string nome, string contenuto)
    {
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(radice, cartella));
        File.WriteAllText(Path.Combine(radice, cartella, $"{id}-{nome}"), contenuto);
        return new RecordFile(id, cartella, nome, Encoding.UTF8.GetByteCount(contenuto));
    }

    private Analisi Analizza(params RecordFile[] records)
    {
        container.CreateIfNotExists();
        return CopiaArchivio.Analizza(records, records.Select(r => r.ID).ToHashSet(), CopiaArchivio.LeggiFile(radice), radice, CopiaArchivio.LeggiBlob(container));
    }

    [AzuriteFact]
    public void Copia_crea_blob_con_nome_ID_metadati_MD5_e_dimensione()
    {
        var r = Scrivi("dipendente", "Idoneità sanitaria.pdf", "%PDF- contenuto");

        var esito = CopiaArchivio.Copia(Analizza(r), container, new Opzioni());

        Assert.Equal(1, esito.Copiati);
        Assert.Empty(esito.Errori);
        var p = container.GetBlobClient(r.ID.ToString()).GetProperties().Value;
        Assert.Equal(r.Size, p.ContentLength);
        Assert.Equal("application/pdf", p.ContentType);
        Assert.Equal(MD5.HashData(Encoding.UTF8.GetBytes("%PDF- contenuto")), p.ContentHash);
        Assert.Equal("Idoneità sanitaria.pdf", Uri.UnescapeDataString(p.Metadata[ArchivioBlob.MetadatoNomeFile]));
        Assert.Equal("dipendente", Uri.UnescapeDataString(p.Metadata[ArchivioBlob.MetadatoCartella]));
    }

    [AzuriteFact]
    public void Rilanciando_i_blob_uguali_non_si_ricopiano_e_il_rapporto_e_lo_stesso()
    {
        var a = Scrivi("azienda", "a.pdf", "uno");
        var b = Scrivi("azienda", "b.pdf", "due");
        Scrivi("azienda", "senza-record.pdf", "tre");

        var prima = CopiaArchivio.Copia(Analizza(a, b), container, new Opzioni());
        var modificato = container.GetBlobClient(a.ID.ToString()).GetProperties().Value.LastModified;
        var seconda = CopiaArchivio.Copia(Analizza(a, b), container, new Opzioni());

        Assert.Equal(2, prima.Copiati);
        Assert.Equal(0, seconda.Copiati);
        Assert.Equal(2, seconda.Uguali);
        Assert.Equal(modificato, container.GetBlobClient(a.ID.ToString()).GetProperties().Value.LastModified);
        Assert.Equal(prima.Segnalazioni.Select(s => (s.Categoria, s.Percorso)), seconda.Segnalazioni.Select(s => (s.Categoria, s.Percorso)));
    }

    [AzuriteFact]
    public void Contenuto_cambiato_si_ricopia_nome_cambiato_aggiorna_solo_i_metadati()
    {
        var a = Scrivi("azienda", "a.pdf", "uno");
        var b = Scrivi("azienda", "b.pdf", "due");
        CopiaArchivio.Copia(Analizza(a, b), container, new Opzioni());

        File.WriteAllText(Path.Combine(radice, "azienda", $"{a.ID}-a.pdf"), "UNO");
        File.Move(Path.Combine(radice, "azienda", $"{b.ID}-b.pdf"), Path.Combine(radice, "azienda", $"{b.ID}-b2.docx"));
        var b2 = b with { FileName = "b2.docx" };
        var esito = CopiaArchivio.Copia(Analizza(a, b2), container, new Opzioni());

        Assert.Equal(1, esito.Copiati);
        Assert.Equal(1, esito.MetadatiAggiornati);
        Assert.Equal("UNO", container.GetBlobClient(a.ID.ToString()).DownloadContent().Value.Content.ToString());
        var p = container.GetBlobClient(b.ID.ToString()).GetProperties().Value;
        Assert.Equal("b2.docx", Uri.UnescapeDataString(p.Metadata[ArchivioBlob.MetadatoNomeFile]));
        Assert.EndsWith("wordprocessingml.document", p.ContentType);
        Assert.Equal(MD5.HashData(Encoding.UTF8.GetBytes("due")), p.ContentHash);
    }

    [AzuriteFact]
    public void PulisciBlob_elimina_solo_i_blob_indicati()
    {
        var a = Scrivi("azienda", "a.pdf", "uno");
        var b = Scrivi("azienda", "b.pdf", "due");
        CopiaArchivio.Copia(Analizza(a, b), container, new Opzioni());
        container.GetBlobClient("estraneo.txt").Upload(BinaryData.FromString("x"));

        var eliminati = CopiaArchivio.PulisciBlob(container, new[] { a.ID.ToString(), "estraneo.txt", Guid.NewGuid().ToString() });

        Assert.Equal(2, eliminati);
        Assert.Equal(new[] { b.ID.ToString() }, CopiaArchivio.LeggiBlob(container));
    }

    [AzuriteFact]
    public void File_illeggibile_diventa_un_errore_e_gli_altri_si_copiano()
    {
        var a = Scrivi("azienda", "a.pdf", "uno");
        var b = Scrivi("azienda", "b.pdf", "due");
        var analisi = Analizza(a, b);
        File.Delete(Path.Combine(radice, "azienda", $"{a.ID}-a.pdf"));

        var esito = CopiaArchivio.Copia(analisi, container, new Opzioni());

        Assert.Equal(1, esito.Copiati);
        Assert.Equal(a.ID, Assert.Single(esito.Errori).ID);
    }
}
