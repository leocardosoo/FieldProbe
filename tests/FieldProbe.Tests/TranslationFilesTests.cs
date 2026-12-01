using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FieldProbe.Tests;

/// <summary>
/// Consistency of the translation files of every project (app, Core and drivers):
/// each key exists in both languages, with the same {0}, {1}... and valid formats.
/// A translation with a missing placeholder would only break at runtime, so the test catches it earlier.
/// </summary>
public class TranslationFilesTests
{
    private static readonly Regex Placeholder = new(@"(?<!\{)\{(\d+)(?:[,:][^}]*)?\}(?!\})");

    public static IEnumerable<object[]> ResourcePairs()
    {
        var src = Path.Combine(RepoRoot(), "src");
        foreach (var pt in Directory.EnumerateFiles(src, "Strings.resx", SearchOption.AllDirectories))
        {
            if (pt.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            yield return new object[] { Path.GetRelativePath(src, pt) };
        }
    }

    [Fact]
    public void Todos_os_projetos_tem_traducao()
    {
        // App + Core + 7 drivers
        Assert.Equal(9, ResourcePairs().Count());
    }

    [Theory]
    [MemberData(nameof(ResourcePairs))]
    public void Mesmas_chaves_nos_dois_idiomas(string relativePath)
    {
        var (pt, en) = Load(relativePath);
        Assert.Empty(pt.Keys.Except(en.Keys));
        Assert.Empty(en.Keys.Except(pt.Keys));
    }

    /// <summary>
    /// The resource compiler ignores case in keys: "X.Palavras" and "X.PalavraS"
    /// collide and one of them is silently dropped (the wrong text shows up at runtime).
    /// </summary>
    [Theory]
    [MemberData(nameof(ResourcePairs))]
    public void Chaves_nao_colidem_ignorando_maiusculas(string relativePath)
    {
        var path = Path.Combine(RepoRoot(), "src", relativePath);
        var names = XDocument.Load(path).Root!.Elements("data").Select(d => (string)d.Attribute("name")!).ToList();
        var collisions = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => string.Join(" × ", g))
            .ToList();
        Assert.True(collisions.Count == 0, string.Join("\n", collisions));
    }

    [Theory]
    [MemberData(nameof(ResourcePairs))]
    public void Mesmos_placeholders_nos_dois_idiomas(string relativePath)
    {
        var (pt, en) = Load(relativePath);
        var problems = pt.Keys.Intersect(en.Keys)
            .Where(k => !Indexes(pt[k]).SetEquals(Indexes(en[k])))
            .Select(k => $"{k}: '{pt[k]}' × '{en[k]}'")
            .ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Theory]
    [MemberData(nameof(ResourcePairs))]
    public void Textos_com_placeholder_formatam_sem_erro(string relativePath)
    {
        var (pt, en) = Load(relativePath);
        var args = Enumerable.Range(0, 10).Select(i => (object)i).ToArray();
        var problems = new List<string>();
        foreach (var (key, value) in pt.Concat(en))
        {
            if (!Placeholder.IsMatch(value)) continue;
            try
            {
                _ = string.Format(CultureInfo.InvariantCulture, value, args);
            }
            catch (FormatException ex)
            {
                problems.Add($"{key}: {ex.Message} · '{value}'");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static HashSet<int> Indexes(string text) =>
        Placeholder.Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();

    private static (Dictionary<string, string> Pt, Dictionary<string, string> En) Load(string relativePath)
    {
        var pt = Path.Combine(RepoRoot(), "src", relativePath);
        var en = Path.Combine(Path.GetDirectoryName(pt)!, "Strings.en.resx");
        Assert.True(File.Exists(en), $"Falta {en}");
        return (Read(pt), Read(en));
    }

    private static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FieldProbe.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("FieldProbe.sln não encontrado.");
    }
}
