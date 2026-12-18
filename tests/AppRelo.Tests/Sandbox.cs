using AppRelo.Core;

namespace AppRelo.Tests;

/// <summary>
/// A throw-away folder tree for one test. It lives below the test output folder (or, when that is inside a protected
/// area such as the user profile, at the root of the drive) because AppRelo refuses to touch user-profile paths.
/// Disposing removes it with <see cref="SafeDelete"/>, which never follows the junctions tests create.
/// </summary>
internal sealed class Sandbox : IDisposable
{
    public string Root { get; }

    public Sandbox()
    {
        string parent = Path.Combine(AppContext.BaseDirectory, "work");
        if (PathGuard.ProtectedReason(parent) is not null)
            parent = Path.Combine(Path.GetPathRoot(AppContext.BaseDirectory)!, "apprelo-tests");
        Root = Path.Combine(parent, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Root);
    }

    public string Path_(params string[] parts) => Path.Combine([Root, .. parts]);

    public string Dir(params string[] parts)
    {
        string path = Path_(parts);
        Directory.CreateDirectory(path);
        return path;
    }

    public string File_(string relative, string content = "x")
    {
        string path = Path_(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public Journal NewJournal() => new(Path_("_journal"));

    public void Dispose()
    {
        try { SafeDelete.Tree(Root); }
        catch (Exception) { /* a leftover folder under bin\work is harmless */ }
    }
}
