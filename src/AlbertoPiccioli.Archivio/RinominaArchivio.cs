using System.Text;

namespace FileSystemData.Archivi;

/// <summary>
/// Porta i file di un <see cref="ArchivioDisco"/> dal nome delle versioni precedenti (<c>{ID}-{FileName}</c>)
/// al nome attuale (<c>{ID}{estensione}</c>), partendo dai record e non dai nomi sul disco: si rinominano solo
/// i file che un record cita, con lo stesso calcolo dell'archivio (<see cref="ArchivioDisco.PercorsiAmmessi"/>).
/// </summary>
/// <remarks>
/// Il portale può restare acceso: l'archivio legge entrambi i nomi. <see cref="Esegui"/> scrive un registro
/// CSV (vecchio, nuovo) riga per riga, anche se si interrompe a metà; <see cref="Annulla"/> lo usa per
/// tornare ai nomi vecchi. Un file presente con entrambi i nomi, o più file con lo stesso ID, non si tocca.
/// </remarks>
public static class RinominaArchivio
{
    public enum Stato
    {
        /// <summary>Il file ha il nome vecchio e si rinomina.</summary>
        DaRinominare,
        /// <summary>Il file ha già il nome nuovo.</summary>
        GiaNuovo,
        /// <summary>Nessun file per il record.</summary>
        Mancante,
        /// <summary>Esistono sia il nome nuovo sia uno vecchio, o più file vecchi con lo stesso ID: si decide a mano.</summary>
        Conflitto,
        /// <summary>Cartella o estensione non ammesse: il record non ha un percorso.</summary>
        NonAmmesso,
    }

    /// <summary>Un record e cosa fare del suo file.</summary>
    /// <param name="File">Il record.</param>
    /// <param name="Stato">Cosa si è trovato sul disco.</param>
    /// <param name="Vecchio">Il file trovato col nome vecchio (o i file, in un conflitto).</param>
    /// <param name="Nuovo">Il percorso col nome nuovo.</param>
    /// <param name="Nota">Perché la voce va guardata.</param>
    public sealed record Voce(RiferimentoFile File, Stato Stato, string? Vecchio, string? Nuovo, string? Nota = null);

    public sealed record Risultato(int Rinominati, IReadOnlyList<(Voce Voce, string Errore)> Errori);

    /// <summary>Lo stato di ogni record sul disco. Legge il disco, non cambia niente.</summary>
    public static List<Voce> Analizza(string radice, IEnumerable<RiferimentoFile> files)
    {
        var voci = new List<Voce>();
        foreach (var file in files.Where(f => f.Valido))
        {
            var percorsi = ArchivioDisco.PercorsiAmmessi(radice, file).ToList();
            if (percorsi.Count == 0)
            {
                voci.Add(new Voce(file, Stato.NonAmmesso, null, null));
                continue;
            }
            var nuovo = percorsi[0];
            var esisteNuovo = File.Exists(nuovo);
            // I nomi che il record dà al file. Su Windows "{ID}.PDF" e "{ID}.pdf" sono lo stesso file.
            var esatti = percorsi.Skip(1)
                .Where(p => !(esisteNuovo && ArchivioDisco.StessoPercorso(p, nuovo)) && File.Exists(p))
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                .ToList();
            // Le altre copie con lo stesso ID: il file prima di una rinomina o di una sostituzione delle
            // versioni precedenti, oppure il file stesso se il record ha cambiato nome senza spostarlo.
            var cartella = Path.GetDirectoryName(nuovo)!;
            // Anche nelle sottocartelle "{ID}-..." lasciate da un nome precedente con '/'.
            var altre = Directory.Exists(cartella)
                ? Directory.GetFiles(cartella, $"{file.ID:D}-*")
                    .Concat(Directory.GetDirectories(cartella, $"{file.ID:D}-*").SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories)))
                    .Where(p => !esatti.Any(e => ArchivioDisco.StessoPercorso(e, p))).ToList()
                : [];
            var copie = altre.Count == 0 ? null : $"copie vecchie con lo stesso ID, non toccate: {string.Join(" | ", altre)}";
            voci.Add((esisteNuovo, esatti.Count, altre.Count) switch
            {
                (true, 0, _) => new Voce(file, Stato.GiaNuovo, null, nuovo, copie),
                (true, _, _) => new Voce(file, Stato.Conflitto, string.Join(" | ", esatti), nuovo, "esistono sia il nome nuovo sia il vecchio"),
                (false, 1, _) => new Voce(file, Stato.DaRinominare, esatti[0], nuovo, copie),
                (false, 0, 0) => new Voce(file, Stato.Mancante, null, nuovo),
                (false, 0, 1) => new Voce(file, Stato.DaRinominare, altre[0], nuovo, "nome sul disco diverso dal record"),
                _ => new Voce(file, Stato.Conflitto, string.Join(" | ", esatti.Concat(altre)), nuovo, "più file con lo stesso ID"),
            });
        }
        return voci;
    }

    /// <summary>
    /// Rinomina le voci <see cref="Stato.DaRinominare"/> e scrive ogni rinomina nel <paramref name="registro"/>
    /// appena fatta. Non sovrascrive mai: se il nome nuovo nel frattempo esiste, la voce va negli errori.
    /// </summary>
    public static Risultato Esegui(IEnumerable<Voce> voci, string registro, Action<string>? log = null)
    {
        var errori = new List<(Voce, string)>();
        var fatti = 0;
        using var scrittore = new StreamWriter(registro, append: false, new UTF8Encoding(true)) { AutoFlush = true };
        scrittore.WriteLine("Vecchio;Nuovo");
        foreach (var voce in voci.Where(v => v.Stato == Stato.DaRinominare))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(voce.Nuovo!)!);
                File.Move(voce.Vecchio!, voce.Nuovo!);
                scrittore.WriteLine($"{Csv(voce.Vecchio!)};{Csv(voce.Nuovo!)}");
                fatti++;
                TogliCartelleVuote(Path.GetDirectoryName(voce.Vecchio!)!, Path.GetDirectoryName(voce.Nuovo!)!);
                if (fatti % 1000 == 0)
                {
                    log?.Invoke($"  {fatti} file rinominati...");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errori.Add((voce, ex.Message));
                log?.Invoke($"  Errore su {voce.Vecchio}: {ex.Message}");
            }
        }
        return new Risultato(fatti, errori);
    }

    /// <summary>Riporta ai nomi vecchi i file del registro. Salta chi non c'è più o il cui nome vecchio è di nuovo occupato.</summary>
    public static (int Ripristinati, int Saltati) Annulla(string registro, Action<string>? log = null)
    {
        int ripristinati = 0, saltati = 0;
        foreach (var riga in File.ReadLines(registro).Skip(1).Where(r => r.Length > 0))
        {
            var campi = LeggiCsv(riga);
            if (campi.Count != 2)
            {
                saltati++;
                log?.Invoke($"  Riga non valida: {riga}");
                continue;
            }
            var (vecchio, nuovo) = (campi[0], campi[1]);
            if (File.Exists(nuovo) && !File.Exists(vecchio))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(vecchio)!);
                File.Move(nuovo, vecchio);
                ripristinati++;
            }
            else
            {
                saltati++;
                log?.Invoke($"  Saltato: {nuovo}");
            }
        }
        return (ripristinati, saltati);
    }

    /// <summary>Le voci da guardare (tutte tranne quelle già a posto senza note), in CSV con separatore ';'.</summary>
    public static void ScriviRapporto(IEnumerable<Voce> voci, string percorso)
    {
        using var scrittore = new StreamWriter(percorso, append: false, new UTF8Encoding(true));
        scrittore.WriteLine("Stato;ID;Cartella;Nome;Vecchio;Nuovo;Nota");
        foreach (var v in voci.Where(v => v.Stato != Stato.GiaNuovo || v.Nota is not null))
        {
            scrittore.WriteLine(string.Join(';', new[] { v.Stato.ToString(), v.File.ID.ToString(), v.File.Folder, v.File.FileName, v.Vecchio, v.Nuovo, v.Nota }.Select(c => Csv(c ?? string.Empty))));
        }
    }

    public static string Riepilogo(IReadOnlyCollection<Voce> voci)
    {
        var righe = Enum.GetValues<Stato>().Select(s => $"{s}: {voci.Count(v => v.Stato == s)}").ToList();
        var conCopie = voci.Count(v => v.Stato is Stato.DaRinominare or Stato.GiaNuovo && v.Nota?.StartsWith("copie vecchie", StringComparison.Ordinal) == true);
        if (conCopie > 0)
        {
            righe.Add($"(con copie vecchie dello stesso ID, lasciate dove sono: {conCopie})");
        }
        return string.Join(Environment.NewLine, righe) + Environment.NewLine;
    }

    // La sottocartella lasciata da un nome con '/' delle versioni precedenti, se è rimasta vuota.
    private static void TogliCartelleVuote(string cartella, string fino)
    {
        var limite = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fino));
        var attuale = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cartella));
        while (attuale.Length > limite.Length
            && attuale.StartsWith(limite + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !Directory.EnumerateFileSystemEntries(attuale).Any())
        {
            Directory.Delete(attuale);
            attuale = Path.GetDirectoryName(attuale)!;
        }
    }

    private static string Csv(string valore)
        => valore.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? "\"" + valore.Replace("\"", "\"\"") + "\"" : valore;

    private static List<string> LeggiCsv(string riga)
    {
        var campi = new List<string>();
        var campo = new StringBuilder();
        var traVirgolette = false;
        for (var i = 0; i < riga.Length; i++)
        {
            var c = riga[i];
            if (traVirgolette)
            {
                if (c == '"' && i + 1 < riga.Length && riga[i + 1] == '"') { campo.Append('"'); i++; }
                else if (c == '"') { traVirgolette = false; }
                else { campo.Append(c); }
            }
            else if (c == '"') { traVirgolette = true; }
            else if (c == ';') { campi.Add(campo.ToString()); campo.Clear(); }
            else { campo.Append(c); }
        }
        campi.Add(campo.ToString());
        return campi;
    }
}
