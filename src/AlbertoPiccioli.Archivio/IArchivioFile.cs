namespace FileSystemData.Archivi
{
    /// <summary>
    /// Il file come lo vede l'archivio: ID
    /// (immutabile), cartella e nome. Su disco il percorso dipende da tutti e tre; su Blob la chiave è
    /// solo l'ID e cartella e nome sono metadati.
    /// </summary>
    public sealed record RiferimentoFile(Guid ID, string? Folder, string? FileName)
    {
        public bool Valido => ID != Guid.Empty && !string.IsNullOrEmpty(FileName);
    }

    /// <summary>
    /// Dove stanno i file: il disco (<see cref="ArchivioDisco"/>) o Azure Blob Storage (pacchetto
    /// AlbertoPiccioli.Archivio.Blob). Nel modulo XAF si sceglie all'avvio con <c>FileSystemDataModule.Archivio</c>.
    /// Le operazioni lavorano sul file, non sul percorso.
    /// </summary>
    public interface IArchivioFile
    {
        /// <summary>Nome del provider, per log e messaggi (Disco, Blob).</summary>
        string Nome { get; }

        bool Esiste(RiferimentoFile file);

        /// <summary>Dimensione in byte, o null se il file non c'è.</summary>
        long? Dimensione(RiferimentoFile file);

        /// <summary>Flusso in lettura del file. <see cref="FileNotFoundException"/> se non c'è.</summary>
        Stream Apri(RiferimentoFile file);

        /// <summary>
        /// Scrive il file dal flusso (dalla posizione corrente alla fine) e restituisce i byte scritti.
        /// Se ne scrive meno del previsto lancia <see cref="IOException"/> e non lascia un file parziale.
        /// Un file con la stessa chiave viene sostituito.
        /// </summary>
        long Salva(RiferimentoFile file, Stream contenuto);

        /// <summary>Cancella il file (e su Blob anche le sue versioni). Nessun errore se non c'è.</summary>
        void Elimina(RiferimentoFile file);

        /// <summary>
        /// Il file ha cambiato nome o cartella. Su disco si sposta; su Blob la chiave non cambia e si
        /// aggiornano i metadati.
        /// </summary>
        void Rinomina(RiferimentoFile da, RiferimentoFile a);

        /// <summary>
        /// Vero se i due riferimenti indicano lo stesso oggetto nell'archivio: su disco stesso percorso,
        /// su Blob stesso ID. Serve a non cancellare il file appena scritto quando se ne sostituisce uno.
        /// </summary>
        bool StessoFile(RiferimentoFile a, RiferimentoFile b);
    }
}
