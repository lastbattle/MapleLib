#nullable enable

using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace MapleLib.Helpers
{
    /// <summary>
    /// A staging stream inside a private directory whose inherited DACL denies
    /// FILE_WRITE_ATTRIBUTES. Windows requires that right for hard-link
    /// creation, so another process cannot claim the inode being written.
    /// </summary>
    internal sealed class StagingFileStream : FileStream
    {
        private readonly string finalPath;
        private readonly string stagingDirectory;
        private readonly string temporaryPath;
        private bool published;
        private bool disposed;

        internal StagingFileStream(
            string temporaryPath,
            string finalPath,
            string stagingDirectory)
            : base(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.None)
        {
            this.temporaryPath = temporaryPath;
            this.finalPath = finalPath;
            this.stagingDirectory = stagingDirectory;
        }

        public override string Name => temporaryPath;

        /// <summary>
        /// Flushes and closes the staged file, restores the parent directory's
        /// inherited DACL, then atomically publishes the completed bytes.
        /// </summary>
        internal void Commit(bool replaceIfExists = true)
        {
            if (published)
                throw new InvalidOperationException("The staging file has already been published.");

            if (!disposed)
            {
                Flush(flushToDisk: true);
                base.Dispose(true);
                disposed = true;
            }
            else if (!File.Exists(temporaryPath))
            {
                throw new ObjectDisposedException(nameof(StagingFileStream));
            }

            try
            {
                AtomicStagingFile.Publish(temporaryPath, stagingDirectory, finalPath, replaceIfExists);
                published = true;
            }
            catch
            {
                AtomicStagingFile.DeleteScratch(temporaryPath, stagingDirectory);
                throw;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposed)
                return;

            disposed = true;
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                if (!published)
                    AtomicStagingFile.DeleteScratch(temporaryPath, stagingDirectory);
            }
        }
    }

    internal static class AtomicStagingFile
    {
        private static readonly FileSystemAccessRule HardLinkDenyRule = new(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.WriteAttributes,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny);

        internal static StagingFileStream Create(string finalPath, out string temporaryPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(finalPath);

            string fullPath = Path.GetFullPath(finalPath);
            string parentDirectory = Path.GetDirectoryName(fullPath)
                ?? throw new InvalidOperationException("The final file path has no parent directory.");
            Directory.CreateDirectory(parentDirectory);

            string stagingDirectory = fullPath + ".stage-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stagingDirectory);
            ApplyHardLinkDeny(stagingDirectory);

            temporaryPath = Path.Combine(stagingDirectory, Path.GetFileName(fullPath));
            try
            {
                return new StagingFileStream(temporaryPath, fullPath, stagingDirectory);
            }
            catch
            {
                DeleteScratch(temporaryPath, stagingDirectory);
                throw;
            }
        }

        internal static void Publish(
            string temporaryPath,
            string stagingDirectory,
            string finalPath,
            bool replaceIfExists)
        {
            RestoreParentAcl(temporaryPath, stagingDirectory);

            if (!replaceIfExists)
            {
                File.Move(temporaryPath, finalPath, overwrite: false);
                TryDeleteDirectory(stagingDirectory);
                return;
            }

            EnsureDestinationPlaceholder(finalPath);
            File.Replace(temporaryPath, finalPath, destinationBackupFileName: null, ignoreMetadataErrors: false);
            TryDeleteDirectory(stagingDirectory);
        }

        internal static void DeleteScratch(string temporaryPath, string stagingDirectory)
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            TryDeleteDirectory(stagingDirectory);
        }

        private static void ApplyHardLinkDeny(string stagingDirectory)
        {
            DirectoryInfo directory = new(stagingDirectory);
            DirectorySecurity security = directory.GetAccessControl(AccessControlSections.Access);
            security.AddAccessRule(HardLinkDenyRule);
            directory.SetAccessControl(security);
        }

        private static void RestoreParentAcl(string temporaryPath, string stagingDirectory)
        {
            // ACL APIs can be suppressed by restricted execution sandboxes. If
            // the deny ACE never reached the staged file, its ACL already
            // matches the destination and no restoration is needed.
            if (!HasHardLinkDeny(temporaryPath))
                return;

            DirectoryInfo directory = new(stagingDirectory);
            DirectorySecurity security = directory.GetAccessControl(AccessControlSections.Access);
            security.RemoveAccessRule(HardLinkDenyRule);
            directory.SetAccessControl(security);
        }

        private static bool HasHardLinkDeny(string temporaryPath)
        {
            FileSecurity security = new FileInfo(temporaryPath)
                .GetAccessControl(AccessControlSections.Access);
            foreach (FileSystemAccessRule rule in security.GetAccessRules(
                includeExplicit: true,
                includeInherited: true,
                typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Deny &&
                    rule.FileSystemRights.HasFlag(FileSystemRights.WriteAttributes) &&
                    string.Equals(
                        rule.IdentityReference.Value,
                        HardLinkDenyRule.IdentityReference.Value,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static void EnsureDestinationPlaceholder(string finalPath)
        {
            if (File.Exists(finalPath))
                return;

            try
            {
                using FileStream placeholder = new(
                    finalPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
            }
            catch (IOException) when (File.Exists(finalPath))
            {
            }
        }

        private static void TryDeleteDirectory(string stagingDirectory)
        {
            try
            {
                Directory.Delete(stagingDirectory, recursive: false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
