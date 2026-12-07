using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MapleLib.Helpers;
using Xunit;
using Assert = Xunit.Assert;

namespace MapleLib.Tests;

public sealed class AtomicStagingFileAdversarialTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CommitCannotBeHardLinkedIntoAnotherFile(bool replaceIfExists)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        string finalPath = Path.Combine(root, "published.bin");
        string victimPath = Path.Combine(root, "victim.txt");
        byte[] payload = "archive-controlled-bytes"u8.ToArray();
        int claims = 0;
        bool stop = false;

        try
        {
            File.WriteAllText(victimPath, "original");
            if (replaceIfExists)
            {
                File.WriteAllText(finalPath, "previous");
                File.SetAttributes(finalPath, FileAttributes.Hidden);
            }

            var watcher = new Thread(() =>
            {
                int sequence = 0;
                while (!Volatile.Read(ref stop))
                {
                    string[] stagingDirectories;
                    try
                    {
                        stagingDirectories = Directory.GetDirectories(root, "*.stage-*");
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        continue;
                    }

                    foreach (string stagingDirectory in stagingDirectories)
                    {
                        string[] stagedFiles;
                        try
                        {
                            stagedFiles = Directory.GetFiles(stagingDirectory);
                        }
                        catch (IOException)
                        {
                            continue;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            continue;
                        }

                        foreach (string stagedFile in stagedFiles)
                        {
                            string claimPath = Path.Combine(root, $"claim-{Interlocked.Increment(ref sequence)}.lnk");
                            try
                            {
                                if (CreateHardLink(claimPath, stagedFile, IntPtr.Zero))
                                {
                                    File.Move(claimPath, victimPath, overwrite: true);
                                    Interlocked.Increment(ref claims);
                                    Volatile.Write(ref stop, true);
                                    return;
                                }
                            }
                            catch (IOException)
                            {
                            }
                            catch (UnauthorizedAccessException)
                            {
                            }
                            finally
                            {
                                try { File.Delete(claimPath); } catch (IOException) { }
                            }
                        }
                    }

                    Thread.Yield();
                }
            })
            {
                IsBackground = true,
            };
            watcher.Start();

            for (int attempt = 0; attempt < 64 && claims == 0; attempt++)
            {
                File.WriteAllText(victimPath, "original");
                if (!replaceIfExists && File.Exists(finalPath))
                    File.Delete(finalPath);

                using StagingFileStream staging = AtomicFile.CreateStagingStream(finalPath, out _);
                staging.Write(payload, 0, payload.Length);
                staging.Flush();
                staging.Commit(replaceIfExists);
            }

            Volatile.Write(ref stop, true);
            watcher.Join(2000);

            Assert.Equal(0, claims);
            Assert.Equal("original", File.ReadAllText(victimPath));
            Assert.Equal(payload, File.ReadAllBytes(finalPath));
            if (replaceIfExists)
                Assert.True((File.GetAttributes(finalPath) & FileAttributes.Hidden) != 0);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
}
