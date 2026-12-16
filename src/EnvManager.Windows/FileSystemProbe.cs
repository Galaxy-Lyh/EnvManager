using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvManager.Core.Tools;

namespace EnvManager.Windows;

public sealed class FileSystemProbe : IFileSystemProbe
{
    public bool FileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool DirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public DateTime LastWriteTime(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists)
            {
                return fi.LastWriteTimeUtc;
            }

            var di = new DirectoryInfo(path);
            return di.Exists ? di.LastWriteTimeUtc : DateTime.MinValue;
        }
        catch (Exception)
        {
            return DateTime.MinValue;
        }
    }

    public IReadOnlyList<string> ListDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }
}
