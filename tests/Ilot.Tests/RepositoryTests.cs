using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

/// The files people and AI assistants read must not hide anything from the human eye
/// (invisible or direction-changing characters are used to slip instructions past a review).
public class RepositoryTests
{
    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void No_hidden_characters_in_the_sources_or_instructions()
    {
        string[] extensions = { ".cs", ".xaml", ".md", ".ps1", ".csproj", ".config", ".yml", ".yaml", ".json" };
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Root(), "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Root(), file);
            var parts = rel.Split(Path.DirectorySeparatorChar);
            if (parts.Any(p => p is "bin" or "obj" or ".git" or "publish")) continue;
            if (!extensions.Contains(Path.GetExtension(file))) continue;
            string text = File.ReadAllText(file);
            foreach (var r in text.EnumerateRunes())
                if (Hidden(r.Value) && !(r.Value == 0xFEFF && text[0] == '\uFEFF')) { bad.Add($"{rel}: U+{r.Value:X4}"); break; }
        }
        Assert.Empty(bad);
    }

    private static bool Hidden(int c) =>
        c is >= 0x200B and <= 0x200F or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x2064 or >= 0x2066 and <= 0x2069 or 0xFEFF or >= 0xE0000 and <= 0xE007F;
}
