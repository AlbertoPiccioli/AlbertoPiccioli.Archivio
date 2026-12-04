using DevExpress.ExpressApp;
using DevExpress.ExpressApp.Utils;
using DevExpress.Persistent.Base;
using FileSystemData.Archivi;
using System.ComponentModel;

namespace FileSystemData
{
    /// <summary>
    /// Modulo XAF di <see cref="BusinessObjects.FileSystemStoreObject"/>: i file caricati stanno fuori dal
    /// database, nell'archivio <see cref="Archivio"/> (disco, predefinito, o Azure Blob).
    /// </summary>
    /// <remarks>
    /// Nato dall'esempio DevExpress "How to store file attachments in the file system instead of the
    /// database". Namespace e nomi dei tipi restano quelli dell'esempio: XAF salva i nomi completi dei tipi
    /// nei permessi, nel modello e nell'audit trail, e cambiarli romperebbe i dati esistenti.
    /// </remarks>
    [Description("Salva i file caricati fuori dal database: su disco o su Azure Blob Storage.")]
    public sealed class FileSystemDataModule : ModuleBase
    {
        public static int ReadBytesSize = 0x1000;
#if DEBUG
        public static string FileSystemStoreLocation = @"C:\FileData\";
#else
        public static string FileSystemStoreLocation = string.Format("{0}FileData", PathHelper.GetApplicationFolder());
#endif

        /// <summary>
        /// Dove stanno i file: il disco sotto <see cref="FileSystemStoreLocation"/> (predefinito) o un altro
        /// archivio scelto all'avvio dall'applicazione (per Azure Blob: <c>ArchivioFile.Configura</c> del
        /// pacchetto AlbertoPiccioli.Archivio.Blob).
        /// </summary>
        public static IArchivioFile Archivio { get; set; } = CreaArchivioDisco();

        /// <summary>L'archivio su disco con la radice letta a ogni chiamata da <see cref="FileSystemStoreLocation"/>.</summary>
        public static ArchivioDisco CreaArchivioDisco() => new(() => FileSystemStoreLocation);

        public static void CopyFileToStream(string sourceFileName, Stream destination)
        {
            if (string.IsNullOrEmpty(sourceFileName) || destination == null) return;
            using Stream source = File.OpenRead(sourceFileName);
            CopyStream(source, destination);
        }

        public static void OpenFileWithDefaultProgram(string sourceFileName)
        {
            Guard.ArgumentNotNullOrEmpty(sourceFileName, nameof(sourceFileName));

            using var process = new System.Diagnostics.Process();
            process.StartInfo.UseShellExecute = true;
            process.StartInfo.FileName = sourceFileName;
            process.Start();
        }

        public static void CopyStream(Stream source, Stream destination)
        {
            if (source == null || destination == null) return;
            byte[] buffer = new byte[ReadBytesSize];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                destination.Write(buffer, 0, read);
        }
    }
}
