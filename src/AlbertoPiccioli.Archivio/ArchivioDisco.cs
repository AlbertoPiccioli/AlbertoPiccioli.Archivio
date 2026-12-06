namespace FileSystemData.Archivi;

/// <summary>
/// I file sul disco: <c>{radice}/{Folder}/{ID}{estensione}</c>, con l'estensione di <c>FileName</c> in
/// minuscolo. Il nome originale resta solo nel record: su disco niente percorsi oltre 260 caratteri e
/// niente caratteri (trattino lungo, apostrofo tipografico...) che backup e copie tra server alterano.
/// L'estensione resta perché anteprime e programmi ricavano il formato dal nome.
/// La radice si legge a ogni chiamata, così chi la cambia all'avvio (per esempio
/// <c>FileSystemDataModule.FileSystemStoreLocation</c> nel modulo XAF) non deve ricreare l'archivio.
/// </summary>
/// <remarks>
/// <para>
/// Fino alla 26.1.1 il nome era <c>{ID}-{FileName}</c>. Un file salvato così si legge finché esiste solo
/// quello; scriverlo, rinominarlo o sostituirlo lo porta al nome nuovo. <see cref="RinominaArchivio"/>
/// rinomina in blocco i file esistenti.
/// </para>
/// <para>
/// Cartella e nome del file arrivano anche dal browser e non sono affidabili: un riferimento che porterebbe
/// fuori dalla radice (cartella assoluta o con <c>..</c>) non si scrive, non si legge e non si cancella. Del
/// nome conta solo l'estensione, ridotta a lettere e cifre.
/// </para>
/// </remarks>
public sealed class ArchivioDisco : IArchivioFile
{
    private static readonly object syncRoot = new();

    private const int DimensioneBuffer = 81920;

    // Vietati nell'estensione su qualunque sistema, oltre ai separatori e ai caratteri di controllo.
    private static readonly char[] CaratteriVietati = ['<', '>', ':', '"', '|', '?', '*'];

    private readonly Func<string> radice;

    /// <summary>Archivio con una radice fissa.</summary>
    public ArchivioDisco(string radice)
        : this(() => radice)
    {
        ArgumentException.ThrowIfNullOrEmpty(radice);
    }

    /// <summary>Archivio con la radice letta a ogni chiamata.</summary>
    public ArchivioDisco(Func<string> radice)
    {
        this.radice = radice ?? throw new ArgumentNullException(nameof(radice));
    }

    public string Nome => "Disco";

    /// <summary>La cartella radice attuale.</summary>
    public string Radice => radice();

    /// <summary>Il percorso del file sotto <see cref="Radice"/>, o null: vedi <see cref="Percorso(string, RiferimentoFile)"/>.</summary>
    public string? Percorso(RiferimentoFile file) => Percorso(Radice, file);

    /// <summary>
    /// Il percorso del file sotto <paramref name="radice"/>: <c>{ID}{estensione}</c>, oppure il nome delle
    /// versioni precedenti (<c>{ID}-{FileName}</c>) se esiste solo quello. Null se il riferimento non è
    /// completo o se porterebbe fuori dalla radice. Controlla il disco: per il nome senza I/O vedi
    /// <see cref="NomeSuDisco"/>.
    /// </summary>
    public static string? Percorso(string radice, RiferimentoFile file)
    {
        var nuovo = PercorsoNuovo(radice, file);
        if (nuovo is null || File.Exists(nuovo))
        {
            return nuovo;
        }
        foreach (var altro in PercorsiPrecedenti(radice, file))
        {
            if (File.Exists(altro))
            {
                return altro;
            }
        }
        return nuovo;
    }

    /// <summary>
    /// Tutti i percorsi sotto cui il file può trovarsi, senza controllare il disco: prima il nome attuale,
    /// poi quelli delle versioni precedenti. Vuoto se il riferimento non è ammesso.
    /// </summary>
    public static IEnumerable<string> PercorsiAmmessi(string radice, RiferimentoFile file)
    {
        var nuovo = PercorsoNuovo(radice, file);
        if (nuovo is null)
        {
            return [];
        }
        return PercorsiPrecedenti(radice, file).Prepend(nuovo);
    }

    /// <summary>
    /// Il nome del file sul disco: l'ID e l'estensione di <c>FileName</c> in minuscolo, con le sole lettere e
    /// cifre ASCII (<c>.PDF</c> → <c>.pdf</c>, <c>.pdf'</c> → <c>.pdf</c>; senza estensione solo l'ID).
    /// Null solo se il riferimento non è completo.
    /// </summary>
    public static string? NomeSuDisco(RiferimentoFile file)
        => file.Valido ? file.ID.ToString("D") + EstensioneSuDisco(Estensione(file.FileName!)) : null;

    // L'estensione dell'ultimo segmento del nome, così com'è scritta.
    private static string Estensione(string nome)
    {
        var ultimo = nome.LastIndexOfAny(['/', '\\']);
        return Path.GetExtension(ultimo < 0 ? nome : nome[(ultimo + 1)..]);
    }

    private static string EstensioneSuDisco(string estensione)
    {
        var pulita = new string(estensione.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return pulita.Length == 0 ? string.Empty : "." + pulita;
    }

    private static string? PercorsoNuovo(string radice, RiferimentoFile file)
    {
        var nome = NomeSuDisco(file);
        if (nome is null || !CartellaAmmessa(file.Folder))
        {
            return null;
        }
        var percorso = Path.Combine(radice, Separatori(file.Folder ?? string.Empty), nome);
        return DentroLaRadice(radice, percorso) ? percorso : null;
    }

    /// <summary>
    /// I nomi delle versioni precedenti e degli altri portali: <c>{ID}{estensione}</c> con l'estensione com'è
    /// scritta e in minuscolo (EzDoc la lascia com'è, AHSI la mette in minuscolo, nessuno dei due toglie
    /// apostrofi e simili), poi <c>{ID}-{FileName}</c>.
    /// </summary>
    private static IEnumerable<string> PercorsiPrecedenti(string radice, RiferimentoFile file)
    {
        var cartella = Path.Combine(radice, Separatori(file.Folder ?? string.Empty));
        var estensione = Estensione(file.FileName!);
        if (estensione.IndexOfAny(CaratteriVietati) < 0 && !estensione.Any(char.IsControl))
        {
            var attuale = EstensioneSuDisco(estensione);
            foreach (var altra in new[] { estensione, estensione.ToLowerInvariant() }.Distinct().Where(e => e != attuale))
            {
                yield return Path.Combine(cartella, file.ID.ToString("D") + altra);
            }
        }
        if (NomeAmmesso(file.FileName!))
        {
            var precedente = Path.Combine(cartella, $"{file.ID}-{Separatori(file.FileName!)}");
            if (DentroLaRadice(radice, precedente))
            {
                yield return precedente;
            }
        }
    }

    /// <summary>
    /// Vero se il nome si può usare nel formato delle versioni precedenti (<c>{ID}-{FileName}</c>): niente ':'
    /// né caratteri di controllo. I nomi salvati con un '/' nella descrizione (per esempio "RCT/RCO") stanno
    /// in una sottocartella e restano leggibili se non cominciano con un separatore e non risalgono.
    /// </summary>
    public static bool NomeAmmesso(string nome)
    {
        if (nome.Contains(':') || nome.Any(char.IsControl) || nome[0] is '/' or '\\')
        {
            return false;
        }
        var segmenti = nome.Split('/', '\\');
        return segmenti.Length == 1 || segmenti.All(segmento => segmento.Trim().Trim('.').Length > 0);
    }

    // '/' o '\' indifferentemente: su disco il separatore del sistema.
    private static string Separatori(string percorso)
        => percorso.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

    /// <summary>Vero se la cartella è relativa e non risale: niente radice, unità, ':' o segmenti <c>.</c> e <c>..</c>.</summary>
    public static bool CartellaAmmessa(string? cartella)
    {
        if (string.IsNullOrEmpty(cartella))
        {
            return true;
        }
        // Anche "\\server" su Linux e "/tmp" su Windows: la cartella non comincia mai con un separatore.
        if (Path.IsPathRooted(cartella) || cartella[0] is '/' or '\\' || cartella.Contains(':') || cartella.Any(char.IsControl))
        {
            return false;
        }
        // Windows ignora punti e spazi finali: ".. " e "..." valgono come "..".
        return !cartella.Split('/', '\\').Any(segmento => segmento.Length > 0 && segmento.Trim().Trim('.').Length == 0);
    }

    private static bool DentroLaRadice(string radice, string percorso)
    {
        var radiceCompleta = Path.TrimEndingDirectorySeparator(Path.GetFullPath(radice)) + Path.DirectorySeparatorChar;
        var confronto = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Path.GetFullPath(percorso).StartsWith(radiceCompleta, confronto);
    }

    private string PercorsoPerScrivere(RiferimentoFile file)
        => PercorsoNuovo(Radice, file) ?? throw new InvalidOperationException(file.Valido
            ? $"Nome o cartella del file non ammessi: '{file.Folder}' / '{file.FileName}'."
            : "Il file non ha nome o ID.");

    public bool Esiste(RiferimentoFile file)
    {
        var percorso = Percorso(file);
        return percorso is not null && File.Exists(percorso);
    }

    public long? Dimensione(RiferimentoFile file)
    {
        var percorso = Percorso(file);
        return percorso is not null && File.Exists(percorso) ? new FileInfo(percorso).Length : null;
    }

    public Stream Apri(RiferimentoFile file)
    {
        var percorso = Percorso(file) ?? throw new FileNotFoundException(file.Valido ? "Nome o cartella del file non ammessi." : "Il file non ha nome.");
        return File.OpenRead(percorso);
    }

    /// <summary>
    /// Scrive il file col nome <c>{ID}{estensione}</c>. Se la copia riesce, toglie le copie dello stesso ID col
    /// nome delle versioni precedenti (<c>{ID}-...</c>, estensione com'è scritta) nella stessa cartella.
    /// </summary>
    public long Salva(RiferimentoFile file, Stream contenuto)
    {
        var percorso = PercorsoPerScrivere(file);
        lock (syncRoot)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(percorso)!);
        }

        var attesi = contenuto.CanSeek ? contenuto.Length - contenuto.Position : -1;
        long scritti;
        using (var destinazione = File.Create(percorso))
        {
            contenuto.CopyTo(destinazione, DimensioneBuffer);
            destinazione.Flush();
            scritti = destinazione.Length;
        }
        if (attesi >= 0 && scritti != attesi)
        {
            // Copia interrotta (disco pieno, unità di rete scollegata...): niente file parziale.
            TryDelete(percorso);
            throw new IOException($"Verifica della copia fallita per '{percorso}': attesi {attesi} byte, scritti {scritti}.");
        }
        EliminaNomiPrecedenti(file, percorso);
        return scritti;
    }

    // Le copie col nome {ID}-{qualunque nome} (il file sostituito o rinominato prima di questa versione) e
    // con l'estensione com'è scritta. Il nome nuovo non ha mai il trattino dopo l'ID; "{ID}.PDF" su Windows
    // è lo stesso file appena scritto e resta.
    private void EliminaNomiPrecedenti(RiferimentoFile file, string scritto)
    {
        var cartella = Path.GetDirectoryName(scritto)!;
        var daTogliere = Directory.EnumerateFiles(cartella, $"{file.ID:D}-*")
            .Concat(PercorsiPrecedenti(Radice, file))
            .Where(p => !StessoPercorso(p, scritto))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var vecchio in daTogliere)
        {
            TryDelete(vecchio);
        }
    }

    /// <summary>Cancella il file, col nome attuale e con quelli delle versioni precedenti.</summary>
    public void Elimina(RiferimentoFile file)
    {
        foreach (var percorso in PercorsiAmmessi(Radice, file))
        {
            if (File.Exists(percorso))
            {
                File.Delete(percorso);
            }
        }
    }

    /// <summary>
    /// Il file ha cambiato nome o cartella. Sul disco cambia solo se cambiano cartella o estensione, o se
    /// il file ha ancora il nome delle versioni precedenti.
    /// </summary>
    public void Rinomina(RiferimentoFile da, RiferimentoFile a)
    {
        var vecchio = Percorso(da);
        // Il nome nuovo deve essere ammesso: altrimenti il record cambierebbe nome e il file no.
        var nuovo = a.Valido ? PercorsoPerScrivere(a) : null;
        if (vecchio is null || nuovo is null
            || StessoPercorso(vecchio, nuovo)
            || !File.Exists(vecchio))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(nuovo)!);
        File.Move(vecchio, nuovo);
    }

    /// <summary>Vero se i due riferimenti hanno lo stesso nome sul disco: stessa cartella, ID ed estensione.</summary>
    public bool StessoFile(RiferimentoFile a, RiferimentoFile b)
        => string.Equals(PercorsoNuovo(Radice, a), PercorsoNuovo(Radice, b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Vero se i due percorsi sono lo stesso file: su Windows senza distinguere maiuscole e minuscole.</summary>
    internal static bool StessoPercorso(string a, string b)
        => string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void TryDelete(string percorso)
    {
        try { File.Delete(percorso); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
