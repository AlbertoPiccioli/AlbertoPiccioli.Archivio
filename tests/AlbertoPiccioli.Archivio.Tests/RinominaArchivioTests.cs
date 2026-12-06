using System.Text;
using FileSystemData.Archivi;
using Xunit;

namespace AlbertoPiccioli.Archivio.Tests;

public sealed class RinominaArchivioTests : IDisposable
{
    private readonly string radice = Path.Combine(Path.GetTempPath(), "rinomina-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(radice)) Directory.Delete(radice, recursive: true);
    }

    private string Scrivi(string relativo, string testo = "x")
    {
        var percorso = Path.GetFullPath(Path.Combine(radice, relativo));
        Directory.CreateDirectory(Path.GetDirectoryName(percorso)!);
        File.WriteAllText(percorso, testo);
        return percorso;
    }

    [Fact]
    public void Analizza_classifica_i_record_e_non_tocca_il_disco()
    {
        var daRinominare = new RiferimentoFile(Guid.NewGuid(), "azienda", "Polizza – RCT.pdf");
        var giaNuovo = new RiferimentoFile(Guid.NewGuid(), "azienda", "visura.PDF");
        var mancante = new RiferimentoFile(Guid.NewGuid(), "azienda", "mancante.pdf");
        var conflitto = new RiferimentoFile(Guid.NewGuid(), "azienda", "doppio.pdf");
        var nomeCambiato = new RiferimentoFile(Guid.NewGuid(), "azienda", "nome nel record.pdf");
        var conBarra = new RiferimentoFile(Guid.NewGuid(), "azienda", "SRL-RCT/RCO.pdf");
        var nonAmmesso = new RiferimentoFile(Guid.NewGuid(), "..", "fuori.pdf");
        var vecchio = Scrivi($"azienda/{daRinominare.ID}-Polizza – RCT.pdf");
        Scrivi($"azienda/{giaNuovo.ID}.pdf");
        Scrivi($"azienda/{conflitto.ID}.pdf");
        Scrivi($"azienda/{conflitto.ID}-doppio.pdf");
        var cambiato = Scrivi($"azienda/{nomeCambiato.ID}-nome sul disco.pdf");
        var barra = Scrivi($"azienda/{conBarra.ID}-SRL-RCT/RCO.pdf");

        var voci = RinominaArchivio.Analizza(radice, [daRinominare, giaNuovo, mancante, conflitto, nomeCambiato, conBarra, nonAmmesso])
            .ToDictionary(v => v.File.ID);

        Assert.Equal(RinominaArchivio.Stato.DaRinominare, voci[daRinominare.ID].Stato);
        Assert.Equal(vecchio, voci[daRinominare.ID].Vecchio);
        Assert.Equal(Path.Combine(radice, "azienda", $"{daRinominare.ID}.pdf"), voci[daRinominare.ID].Nuovo);
        Assert.Equal(RinominaArchivio.Stato.GiaNuovo, voci[giaNuovo.ID].Stato);
        Assert.Equal(RinominaArchivio.Stato.Mancante, voci[mancante.ID].Stato);
        Assert.Equal(RinominaArchivio.Stato.Conflitto, voci[conflitto.ID].Stato);
        Assert.Equal(RinominaArchivio.Stato.DaRinominare, voci[nomeCambiato.ID].Stato);
        Assert.Equal(cambiato, voci[nomeCambiato.ID].Vecchio);
        Assert.NotNull(voci[nomeCambiato.ID].Nota);
        Assert.Equal(RinominaArchivio.Stato.DaRinominare, voci[conBarra.ID].Stato);
        Assert.Equal(barra, voci[conBarra.ID].Vecchio);
        Assert.Equal(RinominaArchivio.Stato.NonAmmesso, voci[nonAmmesso.ID].Stato);
        Assert.True(File.Exists(vecchio));
    }

    [Fact]
    public void Esegui_rinomina_scrive_il_registro_e_Annulla_torna_indietro()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "Verbale; “firmato”.pdf");
        var conBarra = new RiferimentoFile(Guid.NewGuid(), "azienda", "SRL-RCT/RCO.pdf");
        var vecchio = Scrivi($"azienda/{file.ID}-Verbale; “firmato”.pdf", "verbale");
        var barra = Scrivi($"azienda/{conBarra.ID}-SRL-RCT/RCO.pdf", "polizza");
        var registro = Path.Combine(radice, "registro.csv");

        var voci = RinominaArchivio.Analizza(radice, [file, conBarra]);
        var esito = RinominaArchivio.Esegui(voci, registro);

        Assert.Equal(2, esito.Rinominati);
        Assert.Empty(esito.Errori);
        Assert.Equal("verbale", File.ReadAllText(Path.Combine(radice, "azienda", $"{file.ID}.pdf")));
        Assert.False(File.Exists(vecchio));
        Assert.False(Directory.Exists(Path.GetDirectoryName(barra)), "la sottocartella vuota del nome con '/' si toglie");
        Assert.All(RinominaArchivio.Analizza(radice, [file, conBarra]), v => Assert.Equal(RinominaArchivio.Stato.GiaNuovo, v.Stato));

        var (ripristinati, saltati) = RinominaArchivio.Annulla(registro);

        Assert.Equal((2, 0), (ripristinati, saltati));
        Assert.Equal("verbale", File.ReadAllText(vecchio));
        Assert.Equal("polizza", File.ReadAllText(barra));
    }

    // Dati veri: 123 record con il file del nome esatto e una copia {ID}-{nome precedente}.
    [Fact]
    public void Una_copia_vecchia_con_lo_stesso_ID_si_segnala_prima_e_dopo_senza_conflitto()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "Rossi - Aggiornamento.pdf");
        var vecchio = Scrivi($"azienda/{file.ID}-Rossi - Aggiornamento.pdf", "attuale");
        var copia = Scrivi($"azienda/{file.ID}-ROSSI - Agg.pdf", "precedente");
        var copiaConBarra = Scrivi($"azienda/{file.ID}-2023-RCT/RCO.pdf", "polizza precedente");

        var prima = Assert.Single(RinominaArchivio.Analizza(radice, [file]));
        Assert.Equal(RinominaArchivio.Stato.DaRinominare, prima.Stato);
        Assert.Equal(vecchio, prima.Vecchio);
        Assert.Contains(copia, prima.Nota);
        Assert.Contains(copiaConBarra, prima.Nota);

        RinominaArchivio.Esegui([prima], Path.Combine(radice, "registro.csv"));

        var dopo = Assert.Single(RinominaArchivio.Analizza(radice, [file]));
        Assert.Equal(RinominaArchivio.Stato.GiaNuovo, dopo.Stato);
        Assert.Contains(copia, dopo.Nota);
        Assert.Equal("attuale", File.ReadAllText(Path.Combine(radice, "azienda", $"{file.ID}.pdf")));
        Assert.True(File.Exists(copia));
    }

    // Dati veri: 94 record il cui nome finisce con ".pdf'".
    [Fact]
    public void Estensione_con_apostrofo_diventa_pdf_anche_per_un_file_gia_col_nome_ID_estensione()
    {
        var legacy = new RiferimentoFile(Guid.NewGuid(), "azienda", "attestato.pdf'");
        var altroPortale = new RiferimentoFile(Guid.NewGuid(), "azienda", "visura.PDF'");
        Scrivi($"azienda/{legacy.ID}-attestato.pdf'");
        Scrivi($"azienda/{altroPortale.ID}.PDF'");

        var voci = RinominaArchivio.Analizza(radice, [legacy, altroPortale]);
        Assert.All(voci, v => Assert.Equal(RinominaArchivio.Stato.DaRinominare, v.Stato));
        RinominaArchivio.Esegui(voci, Path.Combine(radice, "registro.csv"));

        Assert.Equal(
            new[] { $"{legacy.ID}.pdf", $"{altroPortale.ID}.pdf" }.Order(),
            Directory.EnumerateFiles(Path.Combine(radice, "azienda")).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Esegui_non_sovrascrive_un_file_comparso_nel_frattempo()
    {
        var file = new RiferimentoFile(Guid.NewGuid(), "azienda", "a.pdf");
        Scrivi($"azienda/{file.ID}-a.pdf", "vecchio");
        var voci = RinominaArchivio.Analizza(radice, [file]);
        Scrivi($"azienda/{file.ID}.pdf", "caricato ora");

        var esito = RinominaArchivio.Esegui(voci, Path.Combine(radice, "registro.csv"));

        Assert.Equal(0, esito.Rinominati);
        Assert.Single(esito.Errori);
        Assert.Equal("caricato ora", File.ReadAllText(Path.Combine(radice, "azienda", $"{file.ID}.pdf")));
    }
}
