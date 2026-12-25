using System.IO;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace AeroExplorer.Services;

/// <summary>A kind of file the New menu can create, and what a fresh one contains.</summary>
public sealed record NewFileTemplate(string TypeName, string Extension, string? TemplateFile = null, byte[]? Content = null)
{
    /// <summary>Creates the file under a free name in a folder and returns its path.</summary>
    public string CreateIn(string folder)
    {
        string path = FreePath(folder, "New " + TypeName, Extension);
        if (TemplateFile != null)
        {
            File.Copy(TemplateFile, path);
            // Templates can be read-only or old; a new file shouldn't be.
            File.SetAttributes(path, FileAttributes.Normal);
            File.SetLastWriteTime(path, DateTime.Now);
        }
        else
        {
            using var file = new FileStream(path, FileMode.CreateNew);
            file.Write(Content ?? []);
        }
        return path;
    }

    /// <summary>"name.ext", or "name (2).ext" and so on if that's taken.</summary>
    public static string FreePath(string folder, string name, string extension = "")
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        string path = Path.Combine(folder, name + extension);
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
            path = Path.Combine(folder, $"{name} ({n}){extension}");
        return path;
    }
}

/// <summary>The file types programs have added to Windows' New menu (their "ShellNew" registration).</summary>
public static class NewFileTemplates
{
    public static readonly NewFileTemplate Text = new("Text Document", ".txt");

    // Handled above, or made by a wizard rather than from a template.
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".lnk", ".library-ms", ".contact", ".bfc",
    };

    private static readonly Lazy<Task<IReadOnlyList<NewFileTemplate>>> Loading = new(() => Task.Run(Read));

    /// <summary>Text document first, then the registered types by name. Read once, in the background.</summary>
    public static Task<IReadOnlyList<NewFileTemplate>> LoadAsync() => Loading.Value;

    private static IReadOnlyList<NewFileTemplate> Read()
    {
        var found = new List<NewFileTemplate>();
        foreach (var extension in Registry.ClassesRoot.GetSubKeyNames().Where(n => n.StartsWith('.') && !Skipped.Contains(n)))
        {
            try
            {
                if (ReadExtension(extension) is { } template) found.Add(template);
            }
            catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A damaged registration just isn't offered.
            }
        }
        return [Text, .. found.DistinctBy(t => t.TypeName).OrderBy(t => t.TypeName, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static NewFileTemplate? ReadExtension(string extension)
    {
        using var key = Registry.ClassesRoot.OpenSubKey(extension);
        if (key == null) return null;

        // Either right below the extension, or below the program's own entry for it.
        var places = new List<string> { "ShellNew" };
        if (key.GetValue(null) is string program && program.Length > 0) places.Add(program + @"\ShellNew");
        foreach (var place in places)
        {
            using var shellNew = key.OpenSubKey(place);
            if (shellNew == null) continue;
            string type = ShellIconService.GetTypeName("file" + extension, isDirectory: false);
            if (shellNew.GetValue("FileName") is string { Length: > 0 } file)
            {
                if (FindTemplate(file) is { } template) return new NewFileTemplate(type, extension, template);
                continue;
            }
            switch (shellNew.GetValue("Data"))
            {
                case byte[] bytes: return new NewFileTemplate(type, extension, Content: bytes);
                case string text: return new NewFileTemplate(type, extension, Content: Encoding.Default.GetBytes(text));
            }
            if (shellNew.GetValue("NullFile") != null) return new NewFileTemplate(type, extension);
        }
        return null;
    }

    private static string? FindTemplate(string file)
    {
        file = Environment.ExpandEnvironmentVariables(file);
        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Templates),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew"),
        ];
        if (Path.IsPathFullyQualified(file)) return File.Exists(file) ? file : null;
        return folders.Where(f => f.Length > 0).Select(f => Path.Combine(f, file)).FirstOrDefault(File.Exists);
    }
}
