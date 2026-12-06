# AlbertoPiccioli.Archivio

Archivio dei file per applicazioni DevExpress XAF (Blazor, EF Core): i file caricati dagli utenti stanno
fuori dal database, sul disco del server o su Azure Blob Storage, e si sceglie dove con la configurazione.

| Pacchetto | Contenuto | Dipende da |
|---|---|---|
| `AlbertoPiccioli.Archivio` | `IArchivioFile`, `RiferimentoFile`, `ArchivioDisco` | niente |
| `AlbertoPiccioli.Archivio.Xaf` | `FileSystemStoreObject` (`IFileData`), `FileSystemDataModule` | DevExpress XAF EF Core |
| `AlbertoPiccioli.Archivio.Blob` | `ArchivioBlob`, `ArchivioFile` (configurazione), `CopiaArchivio` | Xaf, Azure.Storage.Blobs, Azure.Identity |

## Versioni

Le prime due cifre sono quelle di DevExpress: **26.1.N va con DevExpress 26.1.x** (da 26.1.5, esclusa la
26.2). La terza cifra è il rilascio del pacchetto. Tutti e tre i pacchetti escono sempre con la stessa
versione. I cambiamenti incompatibili dell'API arrivano solo con il passaggio a una nuova major di
DevExpress e sono descritti in [CHANGELOG.md](CHANGELOG.md).

## Uso

```xml
<PackageReference Include="AlbertoPiccioli.Archivio.Blob" Version="26.1.*" />
```

`FileSystemStoreObject` è un'entità EF Core: entra nel modello dalle proprietà di navigazione delle tue
entità (`public virtual FileSystemStoreObject File { get; set; }`) o da un `DbSet<FileSystemStoreObject>`.

All'avvio, prima di qualunque accesso ai file (`Startup.ConfigureServices` del portale e della Web API):

```csharp
FileSystemData.Archivi.ArchivioFile.Configura(Configuration);
```

```jsonc
"FileSystemStore": { "Location": "C:\\FileData" },          // cartella dei file su disco
"FileStorage": {
  "Provider": "Disco",                                       // oppure "Blob"; senza chiave: Disco
  "Blob": {
    "ServiceUri": "https://<account>.blob.core.windows.net", // su Azure: identità gestita, niente chiavi
    "ConnectionString": "UseDevelopmentStorage=true",        // in locale: Azurite (vince su ServiceUri)
    "Container": "documenti"
  }
}
```

Solo disco, senza Azure: basta `AlbertoPiccioli.Archivio.Xaf` e impostare
`FileSystemDataModule.FileSystemStoreLocation`.

Per leggere un file usa `FileSystemStoreObject.Apri()`, `LeggiTutto()` ed `Exists`: valgono per
entrambi gli archivi. `RealFileName` vale solo per il disco.

### Su disco

Il percorso è `{Location}/{Folder}/{ID}{estensione}`, con l'estensione di `FileName` in minuscolo e
con le sole lettere e cifre (`Polizza – RCT.PDF` → `3f2504e0-….pdf`, `attestato.pdf'` → `3f2504e0-….pdf`). Il nome originale resta nel record (`FileName`) ed è quello
proposto allo scaricamento: sul disco niente percorsi oltre 260 caratteri e niente caratteri (trattino
lungo, apostrofo tipografico, accenti) che backup, zip e copie tra server alterano. Rinominare sposta il
file solo se cambiano cartella o estensione. È lo schema di EzDoc e AHSI, che però lasciano l'estensione
com'è scritta (EzDoc anche le maiuscole): l'archivio legge anche quei file, e salvarli o rinominarli in
blocco li porta al nome pulito.

La cartella invece arriva dal codice e resta com'è: l'archivio rifiuta le cartelle assolute, con `..`,
con `:` o che cominciano con un separatore. Al caricamento e quando
si rinomina, `/`, `\` e `:` nel nome diventano `-` (`RCT/RCO` → `RCT-RCO`).

**File salvati fino alla 26.1.1** (`{ID}-{FileName}`, anche quelli in una sottocartella per un `/` nel
nome): si leggono finché esiste solo il nome vecchio. Salvare, sostituire o rinominare il file lo porta al
nome nuovo e toglie le copie `{ID}-…` rimaste. Per rinominarli tutti insieme c'è `RinominaArchivio`:

```csharp
var voci = RinominaArchivio.Analizza(cartellaFile, record);   // prova a vuoto: legge il disco, non cambia niente
RinominaArchivio.ScriviRapporto(voci, "rapporto.csv");        // conflitti, file mancanti, nomi diversi dal record, copie vecchie
var esito = RinominaArchivio.Esegui(voci, "registro.csv");    // rinomina; il registro serve per tornare indietro
RinominaArchivio.Annulla("registro.csv");                     // ai nomi vecchi
```

I record si leggono con `CopiaArchivio.LeggiRecord(dbContext)`. Il portale può restare acceso durante la
rinomina, ma deve già avere questa versione: quelle precedenti non trovano i file col nome nuovo.

Le copie vecchie dello stesso ID (`{ID}-{nome precedente}`, anche in una sottocartella `{ID}-…/`), rimaste
quando un documento è stato rinominato o sostituito con una versione precedente del pacchetto, non si
toccano: finiscono nel rapporto per deciderne a mano. Sui dati di un portale del 3/12/2026 la rinomina di
8.866 file ha richiesto 16 secondi, con 126 copie vecchie segnalate.

### Su Azure Blob

Il nome del blob è l'ID del record e non cambia mai: nome del file e cartella sono metadati. Rinominare
cambia solo i metadati; sostituire il file riscrive lo stesso blob (con il versioning dello Storage
Account la versione precedente resta); eliminare cancella anche versioni e snapshot. Consigliati sul
container: soft delete, versioning e l'accesso con identità gestita (ruolo *Storage Blob Data
Contributor*).

### Copia dal disco a Blob

`CopiaArchivio.Esegui(dbContext, cartellaFile, container, opzioni)` copia ogni file collegato a un
record nel blob con nome uguale all'ID, con i metadati e l'MD5, e scrive un rapporto di quello che non
torna (record senza file, file senza record, record orfani, dimensioni diverse). Il disco non si tocca
e rilanciando i blob uguali non si ricopiano. Serve il `DbContext` dell'applicazione: in ogni portale
basta un piccolo programma console che lo crea e chiama `Esegui`.

## Sviluppo

```powershell
dotnet build
dotnet test     # i test Blob girano solo con Azurite su 127.0.0.1:10000, altrimenti risultano saltati
```

Per compilare serve la licenza DevExpress (variabile d'ambiente `DevExpress_License` o il file della
licenza installato da DevExpress).

Rilascio: aggiorna `CHANGELOG.md`, poi un tag `v26.1.N` sul commit da pubblicare. La pipeline compila,
esegue i test e pubblica i pacchetti.

## Provenienza e licenza

`FileSystemStoreObject` e `FileSystemDataModule` nascono dall'esempio DevExpress
[How to store file attachments in the file system instead of the database](https://github.com/DevExpress-Examples/XAF_how-to-store-file-attachments-in-the-file-system-instead-of-the-database)
(fornito "as is"). Namespace e nomi dei tipi sono rimasti quelli dell'esempio perché XAF salva i nomi
completi dei tipi nei permessi, nel modello e nell'audit trail.

Il resto del codice è di Alberto Piccioli, con licenza [MIT](LICENSE).
