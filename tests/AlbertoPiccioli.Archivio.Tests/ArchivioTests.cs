#nullable enable

using System.Net.Sockets;
using System.Text;
using Azure.Storage.Blobs;
using DevExpress.ExpressApp;
using DevExpress.ExpressApp.Utils;
using FileSystemData;
using FileSystemData.Archivi;
using FileSystemData.BusinessObjects;
using Microsoft.Extensions.Configuration;

namespace AlbertoPiccioli.Archivio.Tests;

/// <summary>
/// Un [Fact] che gira solo se Azurite risponde su 127.0.0.1:10000 (container "azurite" o
/// <c>azurite-blob</c>): altrimenti il test risulta saltato, con il motivo.
/// </summary>
public sealed class AzuriteFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> Disponibile = new(() =>
    {
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync("127.0.0.1", 10000).Wait(TimeSpan.FromSeconds(1)) && client.Connected;
        }
        catch
        {
            return false;
        }
    });

    public AzuriteFactAttribute()
    {
        if (!Disponibile.Value)
        {
            Skip = "Azurite non è in esecuzione su 127.0.0.1:10000 (docker start azurite)";
        }
    }
}

/// <summary>
/// L'archivio dei file: provider Disco (il comportamento di sempre) e Blob su Azurite. Le classi
/// sono nella stessa collezione perché <see cref="FileSystemDataModule.Archivio"/> e la cartella dei file
/// sono statici.
/// </summary>
[CollectionDefinition("Archivio dei file", DisableParallelization = true)]
public sealed class ArchivioCollection;

[Collection("Archivio dei file")]
public sealed class ArchivioDiscoTests : IDisposable
{
    private readonly string cartella = Path.Combine(Path.GetTempPath(), "archivio-test-" + Guid.NewGuid().ToString("N"));
    private readonly string cartellaPrima = FileSystemDataModule.FileSystemStoreLocation;
    private readonly IArchivioFile archivioPrima = FileSystemDataModule.Archivio;
    private readonly ArchivioDisco archivio = FileSystemDataModule.CreaArchivioDisco();

    public ArchivioDiscoTests()
    {
        FileSystemDataModule.FileSystemStoreLocation = cartella;
        FileSystemDataModule.Archivio = archivio;
    }

    public void Dispose()
    {
        FileSystemDataModule.FileSystemStoreLocation = cartellaPrima;
        FileSystemDataModule.Archivio = archivioPrima;
        if (Directory.Exists(cartella)) Directory.Delete(cartella, recursive: true);
    }

    [Fact]
    public void Salva_Scrive_in_cartella_ID_ed_estensione_in_minuscolo()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "Documento — d’identità.PDF");

        var scritti = archivio.Salva(file, new MemoryStream(Encoding.UTF8.GetBytes("contenuto")));

        var percorso = Path.Combine(cartella, "azienda", $"{file.ID}.pdf");
        Assert.Equal(9, scritti);
        Assert.True(File.Exists(percorso));
        Assert.Equal(percorso, archivio.Percorso(file));
        Assert.Equal(9, archivio.Dimensione(file));
    }

    [Fact]
    public void Rinomina_Sposta_il_file_ed_Elimina_lo_toglie()
    {
        var vecchio = new RiferimentoFile(Guid.NewGuid(), "a", "vecchio.pdf");
        var nuovo = vecchio with { Folder = "b", FileName = "nuovo.pdf" };
        archivio.Salva(vecchio, new MemoryStream(new byte[] { 1, 2, 3 }));

        archivio.Rinomina(vecchio, nuovo);

        Assert.False(archivio.Esiste(vecchio));
        Assert.True(archivio.Esiste(nuovo));
        Assert.False(archivio.StessoFile(vecchio, nuovo));

        archivio.Elimina(nuovo);
        Assert.False(archivio.Esiste(nuovo));
        archivio.Elimina(nuovo); // nessun errore se non c'è
    }

    [Fact]
    public void FileSystemStoreObject_Legge_e_rinomina_tramite_l_archivio()
    {
        var file = NuovoFile("azienda", "lettera.pdf", "ciao");

        Assert.True(file.Exists);
        Assert.False(file.Corrupted);
        Assert.Equal("ciao", Encoding.UTF8.GetString(file.LeggiTutto()!));

        file.Rename("lettera firmata.pdf");

        Assert.Equal("lettera firmata.pdf", file.FileName);
        Assert.True(File.Exists(Path.Combine(cartella, "azienda", $"{file.ID}.pdf")));
        Assert.Equal("ciao", Encoding.UTF8.GetString(file.LeggiTutto()!));

        file.Rename("lettera firmata.docx");

        Assert.False(File.Exists(Path.Combine(cartella, "azienda", $"{file.ID}.pdf")));
        Assert.True(File.Exists(Path.Combine(cartella, "azienda", $"{file.ID}.docx")));
    }

    // ---------------------------------------------------------------- nomi delle versioni precedenti

    private string FileVecchio(RiferimentoFile file, string testo)
    {
        var percorso = Path.Combine(cartella, file.Folder!, $"{file.ID}-{file.FileName}");
        Directory.CreateDirectory(Path.GetDirectoryName(percorso)!);
        File.WriteAllText(percorso, testo);
        return percorso;
    }

    [Fact]
    public void File_col_nome_precedente_si_legge_finche_c_e_solo_quello()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "Polizza – RCT.pdf");
        var vecchio = FileVecchio(file, "polizza");

        Assert.Equal(vecchio, archivio.Percorso(file));
        Assert.True(archivio.Esiste(file));
        Assert.Equal(7, archivio.Dimensione(file));
        using var letto = new StreamReader(archivio.Apri(file));
        Assert.Equal("polizza", letto.ReadToEnd());
    }

    [Fact]
    public void Salvare_toglie_le_copie_col_nome_precedente()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "contratto.pdf");
        var vecchio = FileVecchio(file, "vecchio");
        var conAltroNome = FileVecchio(file with { FileName = "bozza contratto.pdf" }, "bozza");
        var altroId = FileVecchio(new RiferimentoFile(Guid.NewGuid(), "azienda", "contratto.pdf"), "altro");

        archivio.Salva(file, new MemoryStream(Encoding.UTF8.GetBytes("nuovo")));

        Assert.False(File.Exists(vecchio));
        Assert.False(File.Exists(conAltroNome));
        Assert.True(File.Exists(altroId));
        Assert.Equal(Path.Combine(cartella, "azienda", $"{file.ID}.pdf"), archivio.Percorso(file));
    }

    [Fact]
    public void Rinominare_porta_il_file_al_nome_nuovo()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "visura.pdf");
        var vecchio = FileVecchio(file, "visura");

        archivio.Rinomina(file, file with { FileName = "visura camerale.pdf" });

        Assert.False(File.Exists(vecchio));
        Assert.True(File.Exists(Path.Combine(cartella, "azienda", $"{file.ID}.pdf")));
    }

    [Fact]
    public void Elimina_toglie_anche_il_file_col_nome_precedente()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "visura.pdf");
        var vecchio = FileVecchio(file, "visura");

        archivio.Elimina(file);

        Assert.False(File.Exists(vecchio));
    }

    [Fact]
    public void Sostituire_il_file_con_uno_dello_stesso_formato_non_lascia_copie()
    {
        var file = NuovoFile("azienda", "attestato.pdf", "uno");
        FileVecchio(file.Riferimento, "residuo");

        ((DevExpress.Persistent.Base.IFileData)file).LoadFromStream("attestato firmato.pdf", new MemoryStream(Encoding.UTF8.GetBytes("due")));
        archivio.Salva(file.Riferimento, file.TempSourceStream);

        Assert.Equal([$"{file.ID}.pdf"], Directory.EnumerateFiles(Path.Combine(cartella, "azienda")).Select(Path.GetFileName));
        Assert.Equal("due", Encoding.UTF8.GetString(file.LeggiTutto()!));
    }

    [Theory]
    [InlineData("documento.pdf", ".pdf")]
    [InlineData("FOTO.JPG", ".jpg")]
    [InlineData("senza estensione", "")]
    [InlineData("archivio.tar.gz", ".gz")]
    [InlineData(@"C:\Users\mario\attestato.pdf", ".pdf")]
    [InlineData("attestato.pdf'", ".pdf")]
    [InlineData("documento.p:df", ".pdf")]
    [InlineData("documento.pd?", ".pd")]
    [InlineData("foto.jpègg", ".jpgg")]
    [InlineData("nome.'", "")]
    public void NomeSuDisco_e_ID_piu_estensione(string nome, string estensione)
    {
        var id = Guid.NewGuid();
        Assert.Equal(id + estensione, ArchivioDisco.NomeSuDisco(new RiferimentoFile(id, "azienda", nome)));
    }

    [Fact]
    public void File_con_l_estensione_come_scritta_si_legge_e_salvando_prende_il_nome_pulito()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "attestato.pdf'");
        var vecchio = Path.Combine(cartella, "azienda", $"{file.ID}.pdf'");
        Directory.CreateDirectory(Path.GetDirectoryName(vecchio)!);
        File.WriteAllText(vecchio, "uno");

        Assert.Equal(vecchio, archivio.Percorso(file));
        Assert.True(archivio.Esiste(file));

        archivio.Salva(file, new MemoryStream(Encoding.UTF8.GetBytes("due")));

        Assert.Equal([Path.Combine(cartella, "azienda", $"{file.ID}.pdf")], Directory.EnumerateFiles(Path.Combine(cartella, "azienda")));
    }

    [Fact]
    public void FileSystemStoreObject_Senza_file_LeggiTutto_restituisce_null()
    {
        var file = new FileSystemStoreObject();
        ImpostaId(file, Guid.NewGuid());
        file.FileName = "mancante.pdf";

        Assert.False(file.Exists);
        Assert.Null(file.LeggiTutto());
    }

    // ---------------------------------------------------------------- percorsi fuori dall'archivio

    public static TheoryData<string> NomiConPercorso => new()
    {
        @"..\..\..\fuori.txt",
        "../../../fuori.txt",
        "/fuori.txt",
        @"\fuori.txt",
        "sotto//fuori.txt",
        "sotto/../../fuori.txt",
        "nome:flusso.txt",
    };

    [Theory]
    [MemberData(nameof(NomiConPercorso))]
    public void Nome_con_un_percorso_resta_nella_cartella_del_file(string nome)
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", nome);
        var atteso = Path.Combine(cartella, "azienda", $"{file.ID}.txt");

        archivio.Salva(file, new MemoryStream(new byte[] { 1 }));

        Assert.Equal(atteso, archivio.Percorso(file));
        Assert.Equal([atteso], Directory.EnumerateFiles(cartella, "*", SearchOption.AllDirectories));
    }

    public static TheoryData<string?, string> RiferimentiFuori => new()
    {
        { "..", "fuori.txt" },
        { @"azienda\..\..", "fuori.txt" },
        { "azienda/.. /..", "fuori.txt" },
        { @"C:\Windows\Temp", "fuori.txt" },
        { "/tmp", "fuori.txt" },
        { @"\\server\condivisa", "fuori.txt" },
    };

    [Theory]
    [MemberData(nameof(RiferimentiFuori))]
    public void Nome_o_cartella_che_escono_dall_archivio_non_si_scrivono_ne_si_leggono(string? cartellaFile, string nome)
    {
        var file = new RiferimentoFile(Guid.NewGuid(), cartellaFile, nome);

        Assert.Null(archivio.Percorso(file));
        Assert.Throws<InvalidOperationException>(() => archivio.Salva(file, new MemoryStream(new byte[] { 1 })));
        Assert.Throws<FileNotFoundException>(() => archivio.Apri(file));
        Assert.False(archivio.Esiste(file));
        Assert.Null(archivio.Dimensione(file));
        archivio.Elimina(file); // nessun effetto, nessun errore
        Assert.False(Directory.Exists(cartella) && Directory.EnumerateFiles(cartella, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void Elimina_con_nome_che_risale_non_cancella_il_file_fuori()
    {
        // Un file vero accanto alla cartella dell'archivio, raggiungibile con "..".
        Directory.CreateDirectory(Path.Combine(cartella, "azienda"));
        var id = Guid.NewGuid();
        var fuori = Path.Combine(cartella, "segreto.txt");
        Directory.CreateDirectory(Path.Combine(cartella, "azienda", $"{id}-x"));
        File.WriteAllText(fuori, "non toccare");

        archivio.Elimina(new RiferimentoFile(id, "azienda", @"x\..\..\segreto.txt"));

        Assert.True(File.Exists(fuori));
    }

    [Fact]
    public void Rinomina_verso_un_nome_che_esce_dall_archivio_si_ferma()
    {
        var vecchio = new RiferimentoFile(Guid.NewGuid(), "a", "vecchio.pdf");
        archivio.Salva(vecchio, new MemoryStream(new byte[] { 1, 2, 3 }));

        Assert.Throws<InvalidOperationException>(() => archivio.Rinomina(vecchio, vecchio with { Folder = @"..\.." }));
        Assert.True(archivio.Esiste(vecchio));
    }

    [Fact]
    public void Sottocartelle_e_nomi_con_punti_restano_ammessi()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), @"azienda\2026", "verbale..firmato.v2.pdf");

        archivio.Salva(file, new MemoryStream(new byte[] { 1 }));

        Assert.True(File.Exists(Path.Combine(cartella, "azienda", "2026", $"{file.ID}.pdf")));
    }

    [Fact]
    public void Nome_salvato_con_una_barra_resta_leggibile_e_si_rinomina()
    {
        // Le versioni precedenti salvavano "IDEOLOGICA SRL-RCT/RCO.pdf" in una sottocartella.
        var vecchio = new RiferimentoFile(Guid.NewGuid(), "azienda", "IDEOLOGICA SRL-RCT/RCO.pdf");
        var sottocartella = Path.Combine(cartella, "azienda", $"{vecchio.ID}-IDEOLOGICA SRL-RCT");
        Directory.CreateDirectory(sottocartella);
        File.WriteAllText(Path.Combine(sottocartella, "RCO.pdf"), "polizza");

        Assert.True(archivio.Esiste(vecchio));
        using (var letto = new StreamReader(archivio.Apri(vecchio)))
        {
            Assert.Equal("polizza", letto.ReadToEnd());
        }

        var nuovo = vecchio with { FileName = FileSystemStoreObject.NomeSicuro(vecchio.FileName!) };
        archivio.Rinomina(vecchio, nuovo);

        Assert.Equal("IDEOLOGICA SRL-RCT-RCO.pdf", nuovo.FileName);
        Assert.True(File.Exists(Path.Combine(cartella, "azienda", $"{vecchio.ID}.pdf")));
        Assert.False(Directory.Exists(sottocartella) && Directory.EnumerateFiles(sottocartella).Any());
    }

    [Theory]
    [InlineData("IDEOLOGICA SRL-RCT/RCO.pdf", "IDEOLOGICA SRL-RCT-RCO.pdf")]
    [InlineData(@"C:\Users\mario\attestato.pdf", "C--Users-mario-attestato.pdf")]
    [InlineData("../../../appsettings.json", "..-..-..-appsettings.json")]
    [InlineData(@"..\..\web.config", "..-..-web.config")]
    [InlineData("nome:flusso.pdf", "nome-flusso.pdf")]
    [InlineData("../", "file")]
    [InlineData("verbale firmato.pdf", "verbale firmato.pdf")]
    public void NomeSicuro_senza_separatori_ne_due_punti(string nome, string atteso)
        => Assert.Equal(atteso, FileSystemStoreObject.NomeSicuro(nome));

    [Fact]
    public void LoadFromStream_con_un_percorso_dal_browser_salva_nella_cartella_giusta()
    {
        var file = new FileSystemStoreObject();
        ImpostaId(file, Guid.NewGuid());
        file.Folder = "azienda";

        ((DevExpress.Persistent.Base.IFileData)file).LoadFromStream(@"..\..\..\web.config", new MemoryStream(Encoding.UTF8.GetBytes("x")));
        archivio.Salva(file.Riferimento, file.TempSourceStream);

        Assert.Equal("..-..-..-web.config", file.FileName);
        Assert.True(File.Exists(Path.Combine(cartella, "azienda", $"{file.ID}.config")));
    }

    [Fact]
    public void Rename_verso_una_cartella_fuori_lascia_il_record_com_era()
    {
        var file = NuovoFile("azienda", "lettera.pdf", "ciao");

        Assert.Throws<InvalidOperationException>(() => file.Rename("lettera.pdf", @"..\.."));

        Assert.Equal("azienda", file.Folder);
        Assert.True(file.Exists);
    }

    internal static FileSystemStoreObject NuovoFile(string cartella, string nome, string testo)
    {
        var file = new FileSystemStoreObject();
        ImpostaId(file, Guid.NewGuid());
        file.Folder = cartella;
        file.FileName = nome;
        FileSystemDataModule.Archivio.Salva(file.Riferimento, new MemoryStream(Encoding.UTF8.GetBytes(testo)));
        return file;
    }

    internal static void ImpostaId(FileSystemStoreObject file, Guid id)
        => typeof(DevExpress.Persistent.BaseImpl.EF.BaseObject).GetProperty("ID")!.SetValue(file, id);
}

[Collection("Archivio dei file")]
public sealed class ArchivioFileConfigurazioneTests : IDisposable
{
    private readonly IArchivioFile archivioPrima = FileSystemDataModule.Archivio;
    private readonly string cartellaPrima = FileSystemDataModule.FileSystemStoreLocation;

    public void Dispose()
    {
        FileSystemDataModule.Archivio = archivioPrima;
        FileSystemDataModule.FileSystemStoreLocation = cartellaPrima;
    }

    private static IConfiguration Config(params (string Chiave, string Valore)[] valori)
        => new ConfigurationBuilder().AddInMemoryCollection(valori.ToDictionary(v => v.Chiave, v => (string?)v.Valore)).Build();

    [Fact]
    public void Senza_provider_l_archivio_e_il_disco()
    {
        Assert.IsType<ArchivioDisco>(ArchivioFile.Configura(Config(("FileSystemStore:Location", @"C:\FileData\prova"))));
        Assert.Equal(@"C:\FileData\prova", FileSystemDataModule.FileSystemStoreLocation);
    }

    [Fact]
    public void Provider_sconosciuto_o_Blob_senza_indirizzo_fermano_l_avvio()
    {
        Assert.Throws<InvalidOperationException>(() => ArchivioFile.Configura(Config(("FileStorage:Provider", "Ftp"))));
        Assert.Throws<InvalidOperationException>(() => ArchivioFile.Configura(Config(("FileStorage:Provider", "Blob"))));
    }

    [Fact]
    public void Blob_con_connection_string_usa_il_container_configurato()
    {
        var archivio = ArchivioFile.Configura(Config(
            ("FileStorage:Provider", "Blob"),
            ("FileStorage:Blob:ConnectionString", "UseDevelopmentStorage=true"),
            ("FileStorage:Blob:Container", "prova")));

        Assert.Equal("prova", Assert.IsType<ArchivioBlob>(archivio).Container.Name);
    }

    [Fact]
    public void Tipo_di_contenuto_dall_estensione()
    {
        Assert.Equal("application/pdf", ArchivioBlob.TipoContenuto("Attestato.PDF"));
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ArchivioBlob.TipoContenuto("lettera.docx"));
        Assert.Equal("application/octet-stream", ArchivioBlob.TipoContenuto("senza-estensione"));
    }
}

[Collection("Archivio dei file")]
public sealed class ArchivioBlobTests : IDisposable
{
    private readonly IArchivioFile archivioPrima = FileSystemDataModule.Archivio;
    private readonly BlobContainerClient container;
    private readonly ArchivioBlob archivio;

    public ArchivioBlobTests()
    {
        container = new BlobContainerClient("UseDevelopmentStorage=true", "test-" + Guid.NewGuid().ToString("N"));
        archivio = new ArchivioBlob(container);
        FileSystemDataModule.Archivio = archivio;
    }

    public void Dispose()
    {
        FileSystemDataModule.Archivio = archivioPrima;
        try { container.DeleteIfExists(); } catch { /* Azurite spento: niente da pulire */ }
    }

    [AzuriteFact]
    public void Salva_Crea_il_blob_con_nome_ID_metadati_e_dimensione()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda-1", "Idoneità sanitaria.pdf");
        var contenuto = Encoding.UTF8.GetBytes("%PDF- contenuto di prova");

        var scritti = archivio.Salva(file, new MemoryStream(contenuto));

        var proprieta = container.GetBlobClient(file.ID.ToString()).GetProperties().Value;
        Assert.Equal(contenuto.Length, scritti);
        Assert.Equal(contenuto.Length, proprieta.ContentLength);
        Assert.Equal("application/pdf", proprieta.ContentType);
        Assert.Equal("Idoneità sanitaria.pdf", Uri.UnescapeDataString(proprieta.Metadata[ArchivioBlob.MetadatoNomeFile]));
        Assert.Equal("azienda-1", Uri.UnescapeDataString(proprieta.Metadata[ArchivioBlob.MetadatoCartella]));
    }

    [AzuriteFact]
    public void Apri_Restituisce_il_contenuto_identico()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "a", "dati.bin");
        var contenuto = new byte[300_000];
        new Random(7).NextBytes(contenuto);
        archivio.Salva(file, new MemoryStream(contenuto));

        using var letto = new MemoryStream();
        using (var flusso = archivio.Apri(file)) flusso.CopyTo(letto);

        Assert.Equal(contenuto, letto.ToArray());
    }

    [AzuriteFact]
    public void Rinomina_Non_cambia_il_nome_del_blob_ma_i_metadati()
    {
        var vecchio = new RiferimentoFile(Guid.NewGuid(), "a", "vecchio.pdf");
        var nuovo = vecchio with { Folder = "b", FileName = "nuovo.docx" };
        archivio.Salva(vecchio, new MemoryStream(new byte[] { 1, 2, 3 }));

        archivio.Rinomina(vecchio, nuovo);

        var blob = container.GetBlobClient(vecchio.ID.ToString());
        var proprieta = blob.GetProperties().Value;
        Assert.Equal("nuovo.docx", Uri.UnescapeDataString(proprieta.Metadata[ArchivioBlob.MetadatoNomeFile]));
        Assert.Equal("b", Uri.UnescapeDataString(proprieta.Metadata[ArchivioBlob.MetadatoCartella]));
        Assert.Equal(ArchivioBlob.TipoContenuto("nuovo.docx"), proprieta.ContentType);
        Assert.True(archivio.StessoFile(vecchio, nuovo));
        Assert.Single(container.GetBlobs());
    }

    [AzuriteFact]
    public void Sostituire_il_file_riscrive_lo_stesso_blob()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "a", "doc.pdf");
        archivio.Salva(file, new MemoryStream(Encoding.UTF8.GetBytes("prima")));

        archivio.Salva(file with { FileName = "doc-v2.pdf" }, new MemoryStream(Encoding.UTF8.GetBytes("seconda versione")));

        using var letto = new StreamReader(archivio.Apri(file));
        Assert.Equal("seconda versione", letto.ReadToEnd());
        Assert.Single(container.GetBlobs());
    }

    [AzuriteFact]
    public void Elimina_Toglie_il_blob_e_Apri_dice_file_non_trovato()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "a", "doc.pdf");
        archivio.Salva(file, new MemoryStream(new byte[] { 1 }));

        archivio.Elimina(file);

        Assert.False(archivio.Esiste(file));
        Assert.Null(archivio.Dimensione(file));
        Assert.Throws<FileNotFoundException>(() => archivio.Apri(file));
        archivio.Elimina(file); // nessun errore se non c'è
    }

    [AzuriteFact]
    public void FileSystemStoreObject_Legge_salva_su_flusso_e_rinomina_su_Blob()
    {
        var file = ArchivioDiscoTests.NuovoFile("azienda", "verbale.pdf", "contenuto del verbale");

        Assert.True(file.Exists);
        Assert.Equal("contenuto del verbale", Encoding.UTF8.GetString(file.LeggiTutto()!));

        // SaveToStream è quello che usano lo ZIP della documentazione e i download di XAF
        using var zip = new MemoryStream();
        ((DevExpress.Persistent.Base.IFileData)file).SaveToStream(zip);
        Assert.Equal("contenuto del verbale", Encoding.UTF8.GetString(zip.ToArray()));

        file.Rename("verbale firmato.pdf", "altra-azienda");
        Assert.Equal("contenuto del verbale", Encoding.UTF8.GetString(file.LeggiTutto()!));
        Assert.Single(container.GetBlobs());
    }

    [Fact]
    public void Container_irraggiungibile_Messaggio_comprensibile_e_nessun_blob()
    {
        var irraggiungibile = new BlobContainerClient(
            "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==;BlobEndpoint=http://127.0.0.1:1/devstoreaccount1;",
            "documenti",
            new BlobClientOptions { Retry = { MaxRetries = 0, NetworkTimeout = TimeSpan.FromSeconds(5) } });
        var archivioRotto = new ArchivioBlob(irraggiungibile);

        var errore = Assert.Throws<UserFriendlyException>(() =>
            archivioRotto.Salva(new RiferimentoFile(Guid.NewGuid(), "a", "doc.pdf"), new MemoryStream(new byte[] { 1, 2, 3 })));

        Assert.Contains("archivio dei documenti", errore.Message);
    }
}
