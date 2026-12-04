# Sicurezza

## Versioni supportate

Ricevono correzioni di sicurezza le versioni della major DevExpress corrente (oggi 26.1.x).

## Segnalare una vulnerabilità

Non aprire una issue pubblica. Usa la segnalazione privata di GitHub: scheda **Security** →
**Report a vulnerability**. Rispondo entro una settimana; la correzione esce come nuova versione
26.1.N con una security advisory.

## Cosa fa la libreria per proteggerti

- L'archivio su disco rifiuta i riferimenti che uscirebbero dalla cartella dei file (path traversal) e
  `FileSystemStoreObject` riduce al solo nome i nomi di file con un percorso che arrivano dal browser.
- L'archivio Blob non usa nome e cartella per costruire il nome del blob: la chiave è l'ID del record.
- Nessuna credenziale nel codice: su Azure l'accesso è con identità gestita (`DefaultAzureCredential`).

Resta a carico dell'applicazione: chi può caricare, leggere e cancellare quali file (permessi XAF) e i
controlli sul contenuto (tipo e dimensione dei file accettati).
