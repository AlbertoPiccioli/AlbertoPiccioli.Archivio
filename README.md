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

Il percorso è `{Location}/{Folder}/{ID}-{FileName}`, come nell'esempio DevExpress da cui il modulo è
nato. Nome e cartella possono arrivare dal browser o da descrizioni scritte dagli utenti: al
caricamento e quando si rinomina, `/`, `\` e `:` nel nome diventano `-` (`RCT/RCO` → `RCT-RCO`,
`..\..\web.config` → `..-..-web.config`). L'archivio rifiuta comunque i riferimenti che porterebbero
fuori da `Location`: nomi o cartelle assoluti, con `..`, con `:` o che cominciano con un separatore.
I nomi con un `/` salvati da `FileSystemData` 1.x, finiti in una sottocartella, restano leggibili.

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
