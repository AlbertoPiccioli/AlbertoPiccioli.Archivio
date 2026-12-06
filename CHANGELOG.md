# Novità

## 26.1.2

- **Sul disco i file si chiamano `{ID}{estensione}`** (estensione in minuscolo, solo lettere e cifre:
  `.pdf'` → `.pdf`) invece di
  `{ID}-{FileName}`, come in EzDoc e AHSI: niente percorsi oltre 260 caratteri e niente caratteri che
  backup e copie alterano. Il nome resta nel record. Un nome con un percorso non può più uscire dalla
  cartella del file. Blob non cambia: la chiave era già l'ID.
- I file col nome vecchio si leggono finché esistono; salvare, sostituire o rinominare li porta al nome
  nuovo. `RinominaArchivio` li rinomina in blocco, con prova a vuoto, registro e annullamento, e segnala
  senza toccarle le copie vecchie dello stesso ID.
- Si leggono anche i file `{ID}{estensione com'è scritta}` di EzDoc e AHSI.
- `ArchivioDisco.NomeSuDisco` e `ArchivioDisco.PercorsiAmmessi`; `CopiaArchivio` riconosce entrambi i nomi.
- **Da sapere**: una versione precedente del pacchetto non trova i file salvati con la 26.1.2. Non tornare
  indietro di versione dopo aver caricato o rinominato file.

## 26.1.1

- Prima versione pubblicata su nuget.org (Trusted Publishing da GitHub Actions). Il codice non cambia
  rispetto alla 26.1.0.

## 26.1.0

Prima versione come pacchetti, dal progetto `FileSystemData` (pacchetto `FileSystemData` 1.0.1) e dal
codice dell'archivio Blob di un portale.

- Tre pacchetti: `AlbertoPiccioli.Archivio` (senza dipendenze), `.Xaf` e `.Blob`.
- **Sicurezza**: l'archivio su disco rifiuta i percorsi fuori dalla cartella dei file e
  `FileSystemStoreObject` sostituisce `/`, `\` e `:` nei nomi con `-` (`NomeSicuro`). I nomi con un
  `/` salvati prima, in una sottocartella, restano leggibili.
- **Incompatibile** con il vecchio `FileSystemData`: `ArchivioDisco` riceve la cartella radice nel
  costruttore (`FileSystemDataModule.CreaArchivioDisco()` per quella del modulo) e `Percorso` è un
  metodo d'istanza o `ArchivioDisco.Percorso(radice, file)`.
- `ArchivioBlob`, `ArchivioFile` e `CopiaArchivio` sono nel namespace `FileSystemData.Archivi`.
