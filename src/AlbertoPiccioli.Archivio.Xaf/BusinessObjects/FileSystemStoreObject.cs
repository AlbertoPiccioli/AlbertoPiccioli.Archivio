using System;
using System.IO;
using System.Linq;
using DevExpress.ExpressApp;
using System.ComponentModel;
using DevExpress.Persistent.Base;
using DevExpress.ExpressApp.Utils;
using DevExpress.Persistent.BaseImpl.EF;
using DevExpress.Persistent.Validation;
using DevExpress.ExpressApp.DC;
using System.ComponentModel.DataAnnotations.Schema;
using FileSystemData.Archivi;

namespace FileSystemData.BusinessObjects
{
    /// <summary>
    /// This class enables you to store uploaded files in a centralized file system location instead of the database. You can configure the file system store location via the static FileSystemDataModule.FileSystemStoreLocation property.
    /// I file si leggono e scrivono dall'archivio configurato (<see cref="FileSystemDataModule.Archivio"/>,
    /// disco o Azure Blob): usare <see cref="Apri"/>, <see cref="LeggiTutto"/> ed <see cref="Exists"/>,
    /// non <see cref="RealFileName"/>, che vale solo per il disco.
    /// </summary>
    [DefaultProperty(nameof(FileName))]
    public class FileSystemStoreObject : BaseObject, IFileData, IEmptyCheckable
    {
        private Stream tempSourceStream;
        // Il file da togliere dall'archivio al salvataggio (sostituito o svuotato).
        private RiferimentoFile tempFile;

        private static IArchivioFile Archivio => FileSystemDataModule.Archivio;

        /// <summary>Il file come lo vede l'archivio: ID, cartella e nome attuali.</summary>
        [NotMapped]
        [Browsable(false)]
        public RiferimentoFile Riferimento => new RiferimentoFile(ID, Folder, FileName);

        public virtual string Folder { get; set; }

        /// <summary>Il percorso del file sul disco. Vale solo con l'archivio su disco: per leggere il file usare <see cref="Apri"/>.</summary>
        public string RealFileName => ArchivioDisco.Percorso(FileSystemDataModule.FileSystemStoreLocation, Riferimento);

        [NotMapped]
        [VisibleInDetailView(false), VisibleInListView(false), VisibleInDashboards(false), VisibleInLookupListView(false), VisibleInReports(false)]
        public bool Exists
        {
            get
            {
                return Riferimento.Valido && Archivio.Esiste(Riferimento);
            }
        }

        [NotMapped]
        [VisibleInDetailView(false), VisibleInListView(false), VisibleInDashboards(false), VisibleInLookupListView(false), VisibleInReports(false)]
        public bool Corrupted
        {
            get
            {
                // Il file esiste ed è vuoto
                return Riferimento.Valido && Archivio.Dimensione(Riferimento) == 0;
            }
        }

        protected virtual void SaveFileToStore()
        {
            if (Riferimento.Valido && TempSourceStream != null)
            {
                try
                {
                    TempSourceStream.Position = 0;
                    // L'archivio verifica la lunghezza e non lascia file parziali: in caso di errore
                    // l'eccezione arriva al chiamante.
                    Size = (int)Archivio.Salva(Riferimento, TempSourceStream);
                }
                catch (DirectoryNotFoundException exc)
                {
                    throw new UserFriendlyException(exc);
                }
            }
        }

        /// <summary>Flusso in lettura del file dall'archivio. <see cref="FileNotFoundException"/> se non c'è.</summary>
        public Stream Apri()
        {
            if (!Riferimento.Valido)
            {
                throw new FileNotFoundException("Il file non ha nome.");
            }
            return Archivio.Apri(Riferimento);
        }

        /// <summary>Il contenuto del file, o null se non c'è.</summary>
        public byte[] LeggiTutto()
        {
            if (!Exists)
            {
                return null;
            }
            using var sorgente = Apri();
            using var memoria = new MemoryStream();
            sorgente.CopyTo(memoria);
            return memoria.ToArray();
        }

        [Obsolete("Solo per l'archivio su disco: usare Rename.")]
        public void RenameFrom(string oldName)
        {
            try
            {
                File.Move(oldName, RealFileName);
            }
            catch { }
        }

        /// <summary>Cambia il nome del file. Su disco il file si sposta; su Blob cambia il metadato.</summary>
        public void Rename(string newFileName)
        {
            if (string.IsNullOrEmpty(newFileName))
            {
                throw new ArgumentException("New file name cannot be null or empty.", nameof(newFileName));
            }

            // Prima l'archivio, poi le proprietà: se il nome non è ammesso il record non cambia.
            var nuovo = Riferimento with { FileName = NomeSicuro(newFileName) };
            Archivio.Rinomina(Riferimento, nuovo);
            FileName = nuovo.FileName;
        }

        /// <summary>Cambia nome e cartella del file. Su disco il file si sposta; su Blob cambiano i metadati.</summary>
        public void Rename(string newFileName, string folder)
        {
            if (string.IsNullOrEmpty(newFileName) || string.IsNullOrEmpty(folder))
            {
                throw new ArgumentException("New file name cannot be null or empty.", nameof(newFileName));
            }

            var nuovo = Riferimento with { FileName = NomeSicuro(newFileName), Folder = folder };
            Archivio.Rinomina(Riferimento, nuovo);
            FileName = nuovo.FileName;
            Folder = nuovo.Folder;
        }

        /// <summary>Cancella il file dall'archivio (su Blob anche le versioni). Gli errori vanno nel log, non al chiamante.</summary>
        public void Delete()
        {
            if (!Riferimento.Valido)
            {
                return;
            }
            try
            {
                Archivio.Elimina(Riferimento);
            }
            catch (Exception ex)
            {
                Tracing.Tracer.LogError(new Exception($"Impossibile cancellare il file {ID} dall'archivio {Archivio.Nome}", ex));
            }
        }

        private void RemoveOldFileFromStore()
        {
            //Dennis: We need to remove the old file from the store when saving the current object.
            // Su Blob la chiave è l'ID: il file nuovo ha già sostituito il vecchio e non si cancella niente.
            if (tempFile is { Valido: true } && !Archivio.StessoFile(tempFile, Riferimento))
            {//B222892
                try
                {
                    Archivio.Elimina(tempFile);
                    tempFile = null;
                }
                catch (DirectoryNotFoundException exc)
                {
                    throw new UserFriendlyException(exc);
                }
            }
        }
        public override void OnSaving()
        {
            if (!ObjectSpace.IsObjectToDelete(this))
            {
                SaveFileToStore();
                RemoveOldFileFromStore();

                base.OnSaving();
            }
            else
            {
                base.OnSaving();

                Clear();
            }
        }
        #region IFileData Members
        public void Clear()
        {
            //Dennis: When clearing the file name property we need to save the name of the old file to remove it from the store in the future. You can also setup a separate service for that.
            tempFile ??= Riferimento;
            FileName = string.Empty;
            Size = 0;
        }
        [FieldSize(260)]
        public virtual string FileName { get; set; }

        [Browsable(false)]
        [NotMapped]
        public Stream TempSourceStream
        {
            get { return tempSourceStream; }
            set
            {
                //Michael: The original Stream might be closed after a while (on the web too - T160753)
                if (value == null)
                {
                    tempSourceStream = null;
                }
                else
                {
                    if (value.Length > (long)int.MaxValue) throw new UserFriendlyException("File is too long");
                    tempSourceStream = new MemoryStream((int)value.Length);
                    FileSystemDataModule.CopyStream(value, tempSourceStream);
                    tempSourceStream.Position = 0;
                }
            }
        }
        //Dennis: Fires when uploading a file.
        void IFileData.LoadFromStream(string fileName, Stream source)
        {
            //Dennis: When assigning a new file we need to save the name of the old file to remove it from the store in the future.
            // Il nome arriva dal browser (IFormFile.FileName) e può contenere un percorso: si tiene solo il nome.
            fileName = NomeSicuro(fileName);
            if (fileName != FileName)
            {// updated, old code was: if (string.IsNullOrEmpty(tempFileName))
                tempFile = Riferimento;
            }
            FileName = fileName;
            TempSourceStream = source;
            Size = (int)TempSourceStream.Length;
        }
        //Dennis: Fires when saving or opening a file.
        void IFileData.SaveToStream(Stream destination)
        {
            try
            {
                if (TempSourceStream != null && destination != null)
                {
                    // Contenuto appena caricato (o appena salvato): è quello giusto, anche prima del salvataggio
                    TempSourceStream.Position = 0;
                    FileSystemDataModule.CopyStream(TempSourceStream, destination);
                    TempSourceStream.Position = 0;
                }
                else if (Riferimento.Valido)
                {
                    if (destination == null)
                    {
                        // Solo WinForms con l'archivio su disco
                        FileSystemDataModule.OpenFileWithDefaultProgram(RealFileName);
                    }
                    else
                    {
                        using var sorgente = Archivio.Apri(Riferimento);
                        FileSystemDataModule.CopyStream(sorgente, destination);
                    }
                }
                else if (TempSourceStream != null)
                {
                    FileSystemDataModule.CopyStream(TempSourceStream, destination);
                }
            }
            catch (DirectoryNotFoundException exc)
            {
                throw new UserFriendlyException(exc);
            }
            catch (FileNotFoundException exc)
            {
                throw new UserFriendlyException(exc);
            }
        }

        /// <summary>
        /// Il nome del file con i separatori di cartella e ':' sostituiti da '-' ("RCT/RCO" diventa "RCT-RCO")
        /// e senza caratteri di controllo. Se non resta niente, "file". Il nome viene dalle descrizioni dei
        /// documenti e dal browser: con un separatore il file finirebbe in una sottocartella.
        /// </summary>
        public static string NomeSicuro(string nome)
        {
            if (string.IsNullOrEmpty(nome))
            {
                return nome;
            }
            var pulito = new string(nome
                .Where(c => !char.IsControl(c))
                .Select(c => c is '/' or '\\' or ':' ? '-' : c)
                .ToArray()).Trim();
            return pulito.Trim('.', '-', ' ').Length == 0 ? "file" : pulito;
        }

        public static string ReplaceInvalidChars(string input)
        {
            var output = input;

            output = output.Replace("�", "");

            char[] invalidChars = Path.GetInvalidFileNameChars();
            foreach (char invalidChar in invalidChars)
            {
                output = output.Replace(invalidChar.ToString(), "");
            }

            return output;
        }

        public virtual int Size { get; set; }
        #endregion
        #region IEmptyCheckable Members
        public bool IsEmpty
        {
            //T153149
            get { return FileDataHelper.IsFileDataEmpty(this) || !(TempSourceStream != null || (Riferimento.Valido && Archivio.Esiste(Riferimento))); }
        }
        #endregion
    }
}