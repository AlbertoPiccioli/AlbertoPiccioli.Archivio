# Novità

## 26.1.0

Prima versione come pacchetti, dal progetto `FileSystemData` (pacchetto `FileSystemData` 1.0.1) e dal
codice dell'archivio Blob di un portale.

- Tre pacchetti: `AlbertoPiccioli.Archivio` (senza dipendenze), `.Xaf` e `.Blob`.
- **Sicurezza**: l'archivio su disco rifiuta i percorsi fuori dalla cartella dei file e
  `FileSystemStoreObject` riduce al solo nome i nomi con un percorso che arrivano dal browser
  (`NomeSicuro`).
- **Incompatibile** con il vecchio `FileSystemData`: `ArchivioDisco` riceve la cartella radice nel
  costruttore (`FileSystemDataModule.CreaArchivioDisco()` per quella del modulo) e `Percorso` è un
  metodo d'istanza o `ArchivioDisco.Percorso(radice, file)`.
- `ArchivioBlob`, `ArchivioFile` e `CopiaArchivio` sono nel namespace `FileSystemData.Archivi`.
