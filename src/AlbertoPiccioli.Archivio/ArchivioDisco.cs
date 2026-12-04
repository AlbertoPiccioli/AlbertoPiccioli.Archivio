namespace FileSystemData.Archivi;

/// <summary>
/// I file sul disco: <c>{radice}/{Folder}/{ID}-{FileName}</c>. La radice si legge a ogni chiamata, così
/// chi la cambia all'avvio (per esempio <c>FileSystemDataModule.FileSystemStoreLocation</c> nel modulo XAF)
/// non deve ricreare l'archivio.
/// </summary>
/// <remarks>
/// Cartella e nome del file arrivano anche dal browser e non sono affidabili: un riferimento che porterebbe
/// fuori dalla radice (nome con separatori, cartella assoluta o con <c>..</c>) non si scrive, non si legge
/// e non si cancella.
/// </remarks>
public sealed class ArchivioDisco : IArchivioFile
{
    private static readonly object syncRoot = new();

    private const int DimensioneBuffer = 81920;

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
    /// Il percorso del file sotto <paramref name="radice"/>, o null se il riferimento non è completo o se
    /// porterebbe fuori dalla radice: nome o cartella con ':' o caratteri di controllo, assoluti, che
    /// cominciano con un separatore o con segmenti <c>.</c> e <c>..</c>.
    /// </summary>
    public static string? Percorso(string radice, RiferimentoFile file)
    {
        if (!file.Valido || !NomeAmmesso(file.FileName!) || !CartellaAmmessa(file.Folder))
        {
            return null;
        }
        var cartella = Separatori(file.Folder ?? string.Empty);
        var percorso = Path.Combine(radice, cartella, $"{file.ID}-{Separatori(file.FileName!)}");
        return DentroLaRadice(radice, percorso) ? percorso : null;
    }

    /// <summary>
    /// Vero se il nome si può usare: niente ':' (su Windows unità o flussi alternativi NTFS) né caratteri
    /// di controllo. I nomi nuovi non hanno separatori (<c>FileSystemStoreObject.NomeSicuro</c>); quelli
    /// salvati da versioni precedenti con un '/' nella descrizione (per esempio "RCT/RCO") stanno in una
    /// sottocartella e restano leggibili se, come la cartella, non cominciano con un separatore e non risalgono.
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
        => Percorso(file) ?? throw new InvalidOperationException(file.Valido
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
        return scritti;
    }

    public void Elimina(RiferimentoFile file)
    {
        var percorso = Percorso(file);
        if (percorso is not null && File.Exists(percorso))
        {
            File.Delete(percorso);
        }
    }

    public void Rinomina(RiferimentoFile da, RiferimentoFile a)
    {
        var vecchio = Percorso(da);
        // Il nome nuovo deve essere ammesso: altrimenti il record cambierebbe nome e il file no.
        var nuovo = a.Valido ? PercorsoPerScrivere(a) : null;
        if (vecchio is null || nuovo is null
            || string.Equals(vecchio, nuovo, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(vecchio))
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(nuovo)!);
        File.Move(vecchio, nuovo);
    }

    public bool StessoFile(RiferimentoFile a, RiferimentoFile b)
        => string.Equals(Percorso(a), Percorso(b), StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string percorso)
    {
        try { File.Delete(percorso); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
