using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SiteBuilder;

record SectionInfo(string Key, string Title, string ShortTitle, string Color, string[] DefaultLogos);

class NoteDoc
{
    public string Slug { get; set; } = "";
    public string RelativeSourcePath { get; set; } = "";
    public string Url { get; set; } = ""; // relative from site root, e.g. "notes/ef-core-change-tracker.html" or "index.html"
    public bool IsRootPage { get; set; }
    public string Title { get; set; } = "";
    public string ShortTitle { get; set; } = "";
    public string Section { get; set; } = "00-general";
    public int Order { get; set; } = 999;
    public string Level { get; set; } = "Middle+";
    public string ReadTime { get; set; } = "5 мин";
    public string Summary { get; set; } = "";
    public List<string> Logos { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string RawBody { get; set; } = "";
    public string HtmlBody { get; set; } = "";
    public string PlainText { get; set; } = "";
    public List<TocEntry> Toc { get; set; } = new();
    public HashSet<string> OutgoingLinks { get; set; } = new();
    public HashSet<string> Backlinks { get; set; } = new();
}

record TocEntry(int Level, string Id, string Text);

class Program
{
    private const string RepoUrl = "https://github.com/P4r4cosm/library_knowledge";

    private static readonly Dictionary<string, SectionInfo> Sections = new()
    {
        ["01-databases"]       = new("01-databases",       "01. Базы данных и ORM",          "БД и ORM",      "#2f5f98", ["postgresql", "mssql", "efcore"]),
        ["02-messaging"]       = new("02-messaging",       "02. Брокеры и события",          "Брокеры",       "#d95f02", ["rabbitmq", "kafka"]),
        ["03-observability"]   = new("03-observability",   "03. Логи, метрики, трейсы",      "Мониторинг",    "#b8860b", ["grafana", "prometheus", "loki"]),
        ["04-dotnet-internals"]= new("04-dotnet-internals","04. Внутренности C# и .NET",     ".NET Internals","#6a3d9a", ["csharp", "dotnet"]),
        ["05-backend-aspnet"]  = new("05-backend-aspnet",  "05. Backend и ASP.NET Core",     "ASP.NET Core",  "#1f78b4", ["dotnet", "redis"]),
        ["06-frontend"]        = new("06-frontend",        "06. Frontend, Blazor, MAUI",     "Frontend",      "#e31a1c", ["blazor", "angular", "chrome"]),
        ["07-devops"]          = new("07-devops",          "07. Docker, OpenShift, CI/CD",   "DevOps",        "#008080", ["docker", "openshift", "azuredevops"]),
        ["08-testing"]         = new("08-testing",         "08. Тестирование (xUnit/bUnit)", "Тесты",         "#33a02c", ["xunit", "blazor"]),
        ["09-architecture"]    = new("09-architecture",    "09. Архитектура и распределёнка","Архитектура",   "#8c510a", ["dotnet", "postgresql"]),
        ["10-ai-agents"]       = new("10-ai-agents",       "10. AI-агенты и база знаний",    "AI-агенты",     "#444444", ["git", "markdown"]),
        ["11-algorithms"]      = new("11-algorithms",      "11. Алгоритмы и лайвкодинг",     "Алгоритмы",     "#c51b8a", ["csharp", "leetcode", "dotnet"]),
    };

    private static readonly Dictionary<string, string> LogoLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dotnet"] = ".NET 10",
        ["csharp"] = "C#",
        ["postgresql"] = "PostgreSQL",
        ["mssql"] = "MS SQL",
        ["efcore"] = "EF Core",
        ["rabbitmq"] = "RabbitMQ",
        ["kafka"] = "Kafka",
        ["grafana"] = "Grafana",
        ["prometheus"] = "Prometheus",
        ["loki"] = "Loki",
        ["elasticsearch"] = "Elasticsearch",
        ["opentelemetry"] = "OpenTelemetry",
        ["redis"] = "Redis",
        ["blazor"] = "Blazor",
        ["angular"] = "Angular",
        ["typescript"] = "TypeScript",
        ["docker"] = "Docker",
        ["kubernetes"] = "Kubernetes",
        ["openshift"] = "OpenShift",
        ["azuredevops"] = "Azure Pipelines",
        ["chrome"] = "Browser",
        ["html5"] = "HTML/DOM",
        ["xunit"] = "xUnit",
        ["git"] = "Git",
        ["markdown"] = "Obsidian/MD",
        ["leetcode"] = "LeetCode",
    };

    static int Main(string[] args)
    {
        var repoRoot = FindRepoRoot(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
        var vaultDir = Path.Combine(repoRoot, "vault");
        var assetsDir = Path.Combine(repoRoot, "tools", "SiteBuilder", "assets");
        var outDir = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(repoRoot, "_site");

        if (!Directory.Exists(vaultDir))
        {
            Console.Error.WriteLine($"ERROR: vault directory not found at {vaultDir}");
            return 1;
        }

        Console.WriteLine($"[SiteBuilder] Repo:  {repoRoot}");
        Console.WriteLine($"[SiteBuilder] Vault: {vaultDir}");
        Console.WriteLine($"[SiteBuilder] Out:   {outDir}");

        // Clean output directory
        if (Directory.Exists(outDir))
            Directory.Delete(outDir, recursive: true);
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(Path.Combine(outDir, "notes"));

        // Copy static assets + vault diagrams
        CopyDirectory(assetsDir, Path.Combine(outDir, "assets"));
        var vaultDiagrams = Path.Combine(vaultDir, "diagrams");
        if (Directory.Exists(vaultDiagrams))
            CopyDirectory(vaultDiagrams, Path.Combine(outDir, "assets", "diagrams"));

        // Create .nojekyll for GitHub Pages
        File.WriteAllText(Path.Combine(outDir, ".nojekyll"), "");

        // 1. Discover and parse all markdown notes
        var mdFiles = Directory.GetFiles(vaultDir, "*.md", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.obsidian{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}_templates{Path.DirectorySeparatorChar}"))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var notes = new List<NoteDoc>();
        var notesBySlug = new Dictionary<string, NoteDoc>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in mdFiles)
        {
            var rel = Path.GetRelativePath(vaultDir, file).Replace('\\', '/');
            var slug = Path.GetFileNameWithoutExtension(file);
            var isRoot = !rel.Contains('/');
            var doc = ParseMarkdownFile(file, rel, slug, isRoot);
            if (notesBySlug.ContainsKey(doc.Slug))
            {
                Console.Error.WriteLine($"ERROR: Duplicate note slug '{doc.Slug}' at {rel}");
                return 1;
            }
            notes.Add(doc);
            notesBySlug[doc.Slug] = doc;
        }

        var articleNotes = notes
            .Where(n => !n.IsRootPage)
            .OrderBy(n => n.Section, StringComparer.Ordinal)
            .ThenBy(n => n.Order)
            .ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 2. Resolve wikilinks, convert markdown -> HTML, extract TOC & collect graph edges
        var brokenLinks = new List<string>();
        foreach (var note in notes)
        {
            var rootPrefix = note.IsRootPage ? "" : "../";
            var withWikiLinks = ResolveWikilinks(note, notesBySlug, rootPrefix, brokenLinks);
            var html = MarkdownLite.ToHtml(withWikiLinks);
            html = RewriteImagePaths(html, rootPrefix);
            html = TransformCodeBlocks(html);
            (html, note.Toc) = InjectHeadingIdsAndExtractToc(html);
            note.HtmlBody = html;
            note.PlainText = StripHtml(html);
        }

        if (brokenLinks.Count > 0)
        {
            Console.Error.WriteLine("ERROR: Broken [[wikilinks]] detected:");
            foreach (var b in brokenLinks) Console.Error.WriteLine("  - " + b);
            return 1;
        }

        // Compute backlinks
        foreach (var note in notes)
        {
            foreach (var targetSlug in note.OutgoingLinks)
            {
                if (notesBySlug.TryGetValue(targetSlug, out var target) && !note.IsRootPage)
                {
                    target.Backlinks.Add(note.Slug);
                }
            }
        }

        // 3. Render every note page
        for (int i = 0; i < articleNotes.Count; i++)
        {
            var note = articleNotes[i];
            var prev = i > 0 ? articleNotes[i - 1] : null;
            var next = i < articleNotes.Count - 1 ? articleNotes[i + 1] : null;
            var html = RenderNotePage(note, articleNotes, notesBySlug, prev, next);
            File.WriteAllText(Path.Combine(outDir, note.Url.Replace('/', Path.DirectorySeparatorChar)), html, Encoding.UTF8);
        }

        // Render root pages (index.md, roadmap.md, etc.)
        foreach (var rootDoc in notes.Where(n => n.IsRootPage))
        {
            var body = rootDoc.HtmlBody;
            if (rootDoc.Slug.Equals("index", StringComparison.OrdinalIgnoreCase))
            {
                body = body.Replace("<!-- DIRECTORY_GRID -->", BuildHomeDirectoryGrid(articleNotes));
                body = body.Replace("<!-- STATS_BAR -->", BuildHomeStatsBar(articleNotes));
            }
            var html = RenderRootPage(rootDoc, body, articleNotes);
            File.WriteAllText(Path.Combine(outDir, rootDoc.Url), html, Encoding.UTF8);
        }

        // 4. Render interactive Global Knowledge Graph page (graph.html)
        File.WriteAllText(Path.Combine(outDir, "graph.html"), RenderGraphPage(articleNotes), Encoding.UTF8);

        // 5. Emit graph.json & search-index.json
        WriteGraphJson(outDir, articleNotes, notesBySlug);
        WriteSearchIndexJson(outDir, articleNotes);

        Console.WriteLine($"[SiteBuilder] SUCCESS: Built {articleNotes.Count} articles + {notes.Count(n => n.IsRootPage)} root pages + graph.html.");
        return 0;
    }

    static string FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "vault")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return start;
    }

    static NoteDoc ParseMarkdownFile(string filePath, string relPath, string slug, bool isRoot)
    {
        var text = File.ReadAllText(filePath, Encoding.UTF8).Replace("\r\n", "\n");
        var doc = new NoteDoc
        {
            Slug = slug,
            RelativeSourcePath = relPath,
            IsRootPage = isRoot,
            Url = isRoot ? $"{slug}.html" : $"notes/{slug}.html",
            Section = isRoot ? "00-root" : relPath.Split('/')[0]
        };

        var body = text;
        if (text.StartsWith("---\n"))
        {
            var endIdx = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (endIdx > 0)
            {
                var fm = text.Substring(4, endIdx - 4);
                body = text.Substring(endIdx + 5).TrimStart('\n');
                ParseFrontmatter(fm, doc);
            }
        }

        if (string.IsNullOrWhiteSpace(doc.Title))
            doc.Title = slug;
        if (string.IsNullOrWhiteSpace(doc.ShortTitle))
            doc.ShortTitle = doc.Title.Length > 34 ? doc.Title[..32] + "…" : doc.Title;
        if (doc.Logos.Count == 0 && Sections.TryGetValue(doc.Section, out var secInfo))
            doc.Logos.AddRange(secInfo.DefaultLogos);

        doc.RawBody = body;
        return doc;
    }

    static void ParseFrontmatter(string fm, NoteDoc doc)
    {
        foreach (var rawLine in fm.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var val = line[(colon + 1)..].Trim();

            switch (key)
            {
                case "title": doc.Title = Unquote(val); break;
                case "short_title": doc.ShortTitle = Unquote(val); break;
                case "section": doc.Section = Unquote(val); break;
                case "order": if (int.TryParse(val, out var o)) doc.Order = o; break;
                case "level": doc.Level = Unquote(val); break;
                case "read_time": doc.ReadTime = Unquote(val); break;
                case "summary": doc.Summary = Unquote(val); break;
                case "logos": doc.Logos = ParseYamlInlineArray(val); break;
                case "tags": doc.Tags = ParseYamlInlineArray(val); break;
            }
        }
    }

    static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && ((s.StartsWith('"') && s.EndsWith('"')) || (s.StartsWith('\'') && s.EndsWith('\''))))
            return s[1..^1];
        return s;
    }

    static List<string> ParseYamlInlineArray(string s)
    {
        s = s.Trim();
        if (s.StartsWith('[') && s.EndsWith(']'))
            s = s[1..^1];
        return s.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(Unquote)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .ToList();
    }

    static string ResolveWikilinks(NoteDoc current, Dictionary<string, NoteDoc> bySlug, string rootPrefix, List<string> brokenLinks)
    {
        // Split by fenced code blocks so we never replace [[...]] inside code examples
        var parts = Regex.Split(current.RawBody, @"(```[\s\S]*?```|`[^`\n]+`)");
        var wikiRx = new Regex(@"\[\[([^\[\]|#]+)(?:#([^\[\]|]+))?(?:\|([^\[\]]+))?\]\]");

        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].StartsWith('`')) continue; // code block or inline code
            parts[i] = wikiRx.Replace(parts[i], m =>
            {
                var targetRaw = m.Groups[1].Value.Trim();
                var anchorRaw = m.Groups[2].Value.Trim();
                var labelRaw = m.Groups[3].Value.Trim();

                // Normalize if folder path was included like 01-databases/ef-core-change-tracker
                var slug = targetRaw.Contains('/') ? targetRaw.Split('/').Last() : targetRaw;
                if (slug.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    slug = slug[..^3];

                if (!bySlug.TryGetValue(slug, out var target))
                {
                    brokenLinks.Add($"{current.RelativeSourcePath} -> [[{targetRaw}]]");
                    return $"<span class=\"broken-link\">[{WebUtility.HtmlEncode(labelRaw.Length > 0 ? labelRaw : targetRaw)}]</span>";
                }

                if (!target.IsRootPage && !target.Slug.Equals(current.Slug, StringComparison.OrdinalIgnoreCase))
                    current.OutgoingLinks.Add(target.Slug);

                var href = rootPrefix + target.Url;
                if (!string.IsNullOrEmpty(anchorRaw))
                    href += "#" + SlugifyHeading(anchorRaw);

                var label = string.IsNullOrEmpty(labelRaw) ? target.ShortTitle : labelRaw;
                return $"<a href=\"{href}\" class=\"wikilink\">{WebUtility.HtmlEncode(label)}</a>";
            });
        }
        return string.Concat(parts);
    }

    static string RewriteImagePaths(string html, string rootPrefix)
    {
        // Rewrite src="../diagrams/foo.svg" or src="diagrams/foo.svg" -> "{rootPrefix}assets/diagrams/foo.svg"
        return Regex.Replace(html, @"src=""(?:\.\./)?diagrams/([^""]+)""", $"src=\"{rootPrefix}assets/diagrams/$1\"");
    }

    static string TransformCodeBlocks(string html)
    {
        var rx = new Regex(@"<pre><code(?: class=""language-([^""]+)"")?>([\s\S]*?)</code></pre>");
        return rx.Replace(html, m =>
        {
            var lang = m.Groups[1].Value;
            var code = m.Groups[2].Value;
            var displayLang = string.IsNullOrEmpty(lang) ? "TEXT" : lang.ToUpperInvariant() switch
            {
                "CS" or "CSHARP" => "C#",
                "TS" or "TYPESCRIPT" => "TYPESCRIPT",
                "JS" or "JAVASCRIPT" => "JAVASCRIPT",
                "SH" or "BASH" => "BASH",
                "YML" or "YAML" => "YAML",
                "DOCKERFILE" => "DOCKERFILE",
                "RAZOR" or "CSHTML" => "RAZOR / BLAZOR",
                _ => lang.ToUpperInvariant()
            };
            var hljsLang = lang.ToLowerInvariant() switch
            {
                "cs" => "csharp",
                "razor" or "cshtml" => "xml",
                "sh" => "bash",
                "yml" => "yaml",
                "" => "plaintext",
                _ => lang.ToLowerInvariant()
            };

            return $"""
                <div class="code-block">
                  <div class="code-toolbar">
                    <span class="code-lang">{WebUtility.HtmlEncode(displayLang)}</span>
                    <button type="button" class="copy-btn">[ Копировать ]</button>
                  </div>
                  <pre><code class="language-{WebUtility.HtmlEncode(hljsLang)}">{code}</code></pre>
                </div>
                """;
        });
    }

    static (string html, List<TocEntry> toc) InjectHeadingIdsAndExtractToc(string html)
    {
        var toc = new List<TocEntry>();
        var usedIds = new HashSet<string>();
        var rx = new Regex(@"<h([23])>([\s\S]*?)</h\1>");
        var updated = rx.Replace(html, m =>
        {
            var level = int.Parse(m.Groups[1].Value);
            var inner = m.Groups[2].Value;
            var plain = WebUtility.HtmlDecode(Regex.Replace(inner, "<.*?>", "")).Trim();
            var baseId = SlugifyHeading(plain);
            var id = baseId;
            int suffix = 2;
            while (!usedIds.Add(id)) id = $"{baseId}-{suffix++}";
            toc.Add(new TocEntry(level, id, plain));
            return $"<h{level} id=\"{id}\">{inner}</h{level}>";
        });
        return (updated, toc);
    }

    static string SlugifyHeading(string input)
    {
        var map = new Dictionary<char, string>
        {
            ['а']="a",['б']="b",['в']="v",['г']="g",['д']="d",['е']="e",['ё']="e",['ж']="zh",
            ['з']="z",['и']="i",['й']="y",['к']="k",['л']="l",['м']="m",['н']="n",['о']="o",
            ['п']="p",['р']="r",['с']="s",['т']="t",['у']="u",['ф']="f",['х']="h",['ц']="ts",
            ['ч']="ch",['ш']="sh",['щ']="sch",['ъ']="",['ы']="y",['ь']="",['э']="e",['ю']="yu",['я']="ya"
        };
        var sb = new StringBuilder();
        foreach (var ch in input.ToLowerInvariant())
        {
            if (map.TryGetValue(ch, out var tr)) sb.Append(tr);
            else if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (ch is ' ' or '-' or '_' or '/' or ':') sb.Append('-');
        }
        var res = Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        return string.IsNullOrEmpty(res) ? "sec" : res;
    }

    static string StripHtml(string html)
    {
        var noCode = Regex.Replace(html, @"<pre[\s\S]*?</pre>", " ");
        var noTags = Regex.Replace(noCode, @"<[^>]+>", " ");
        return Regex.Replace(WebUtility.HtmlDecode(noTags), @"\s+", " ").Trim();
    }

    static string BuildSidebarHtml(List<NoteDoc> articles, string activeSlug, string rootPrefix)
    {
        var sb = new StringBuilder();
        sb.AppendLine("""
            <aside id="sidebar" class="sidebar" aria-label="Навигация по базе знаний">
              <div class="sidebar-header-mobile">
                <span>РАЗДЕЛЫ NET.KB</span>
                <button type="button" id="sidebar-close" class="graph-btn">[ X ]</button>
              </div>
              <button type="button" class="sidebar-search-btn" data-open-search>[?] Поиск по базе... (Ctrl+K)</button>
            """);

        foreach (var sec in Sections.Values.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var items = articles.Where(a => a.Section == sec.Key).ToList();
            if (items.Count == 0) continue;

            var containsActive = items.Any(a => a.Slug == activeSlug);
            var openAttr = containsActive || string.IsNullOrEmpty(activeSlug) || activeSlug == "index" ? " open" : "";

            sb.AppendLine($"  <details class=\"nav-group\"{openAttr}>");
            sb.AppendLine($"    <summary>{WebUtility.HtmlEncode(sec.Title)} ({items.Count})</summary>");
            sb.AppendLine("    <ul>");
            foreach (var item in items)
            {
                var cls = item.Slug == activeSlug ? " class=\"active\"" : "";
                sb.AppendLine($"      <li><a href=\"{rootPrefix}{item.Url}\" data-note-id=\"{item.Slug}\"{cls}><span class=\"nav-read-dot\">[ ]</span><span>{WebUtility.HtmlEncode(item.ShortTitle)}</span></a></li>");
            }
            sb.AppendLine("    </ul>");
            sb.AppendLine("  </details>");
        }

        sb.AppendLine($"""
              <div class="sidebar-footer">
                <div><a href="{rootPrefix}index.html">Главная</a> · <a href="{rootPrefix}roadmap.html">Карта тем</a> · <a href="{rootPrefix}graph.html">Граф</a></div>
                <div style="margin-top:5px;"><a href="{RepoUrl}" target="_blank" rel="noopener">GitHub Repo &amp; Примеры кода ↗</a></div>
                <div style="margin-top:4px;">Vault совместим с Obsidian.</div>
              </div>
            </aside>
            <div id="sidebar-backdrop" class="sidebar-backdrop"></div>
            """);

        return sb.ToString();
    }

    static string BuildTopbarHtml(string rootPrefix)
    {
        return $"""
            <header class="topbar">
              <div class="topbar-left">
                <button type="button" id="menu-toggle" class="menu-toggle" aria-label="Меню">[≡]</button>
                <a href="{rootPrefix}index.html" class="site-brand">NET.KB<span class="brand-sub">// Технический справочник (.NET / Web / Infra)</span></a>
              </div>
              <nav class="topbar-nav">
                <span id="progress-pill" class="progress-pill">Прочитано: 0/0</span>
                <a href="{rootPrefix}graph.html">[Граф]</a>
                <a href="{rootPrefix}roadmap.html" class="hide-mobile">[Карта тем]</a>
                <button type="button" id="random-note-btn" class="hide-mobile" title="Случайная статья">[Случайная]</button>
                <select id="theme-select" aria-label="Тема оформления" title="Тема оформления">
                  <option value="paper">Бумага 1999</option>
                  <option value="dark">Тёмная</option>
                  <option value="win95">Win95 / MSDN</option>
                  <option value="borland">Turbo Pascal</option>
                  <option value="matrix">Хакер 1998</option>
                  <option value="amber">Янтарный CRT</option>
                  <option value="geocities">Narod.ru 2001</option>
                  <option value="hotdog">Hotdog Stand</option>
                </select>
                <button type="button" data-open-search title="Поиск (Ctrl+K)">[Поиск]</button>
              </nav>
            </header>
            """;
    }

    static string BuildSearchModalHtml()
    {
        return """
            <div id="search-modal" class="search-modal" role="dialog" aria-modal="true" aria-label="Поиск по базе знаний">
              <div class="search-box">
                <div class="search-box-bar">
                  <span>ПОИСК ПО БАЗЕ ЗНАНИЙ (названия, теги, текст)</span>
                  <button type="button" id="search-close">X</button>
                </div>
                <div class="search-input-wrap">
                  <input id="search-input" type="search" placeholder="Например: outbox, index, span, blazor, openshift..." autocomplete="off">
                </div>
                <div id="search-results" class="search-results"></div>
              </div>
            </div>
            """;
    }

    static string BuildShellHtml(string pageTitle, string rootPrefix, string activeSlug, string sidebarHtml, string mainHtml)
    {
        return $$"""
            <!DOCTYPE html>
            <html lang="ru" data-root-prefix="{{rootPrefix}}">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1.0">
              <meta name="color-scheme" content="light dark">
              <title>{{WebUtility.HtmlEncode(pageTitle)}} — NET.KB</title>
              <script>
                (function () {
                  try {
                    var valid = ['paper','dark','win95','borland','matrix','amber','geocities','hotdog'];
                    var t = localStorage.getItem('netkb_theme_v1');
                    if (t === 'light') t = 'paper';
                    if (valid.indexOf(t) < 0) t = matchMedia('(prefers-color-scheme:dark)').matches ? 'dark' : 'paper';
                    document.documentElement.dataset.theme = t;
                  } catch (e) { }
                })();
              </script>
              <link rel="stylesheet" href="{{rootPrefix}}assets/vendor/vs.min.css">
              <link rel="stylesheet" href="{{rootPrefix}}assets/site.css">
            </head>
            <body data-note-id="{{WebUtility.HtmlEncode(activeSlug)}}">
              {{BuildTopbarHtml(rootPrefix)}}
              <div class="layout">
                {{sidebarHtml}}
                <main class="main">
                  {{mainHtml}}
                </main>
              </div>
              {{BuildSearchModalHtml()}}
              <script src="{{rootPrefix}}assets/vendor/highlight.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-csharp.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-sql.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-yaml.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-dockerfile.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-bash.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-json.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-xml.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-typescript.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-javascript.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-powershell.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-diff.min.js"></script>
              <script src="{{rootPrefix}}assets/vendor/lang-http.min.js"></script>
              <script src="{{rootPrefix}}assets/site.js"></script>
            </body>
            </html>
            """;
    }

    static string RenderNotePage(NoteDoc note, List<NoteDoc> articles, Dictionary<string, NoteDoc> bySlug, NoteDoc? prev, NoteDoc? next)
    {
        const string rootPrefix = "../";
        var secTitle = Sections.TryGetValue(note.Section, out var s) ? s.Title : note.Section;

        var logosHtml = new StringBuilder();
        if (note.Logos.Count > 0)
        {
            logosHtml.AppendLine("<div class=\"tech-stamps\" aria-label=\"Связанные технологии\">");
            foreach (var logo in note.Logos)
            {
                var label = LogoLabels.TryGetValue(logo, out var l) ? l : logo;
                logosHtml.AppendLine($"  <div class=\"tech-stamp\"><img src=\"{rootPrefix}assets/logos/{WebUtility.HtmlEncode(logo)}.svg\" alt=\"{WebUtility.HtmlEncode(label)}\" class=\"raw-logo\"><span>{WebUtility.HtmlEncode(label)}</span></div>");
            }
            logosHtml.AppendLine("</div>");
        }

        var tocHtml = new StringBuilder();
        if (note.Toc.Count >= 2)
        {
            tocHtml.AppendLine("<details class=\"toc-box\" open>");
            tocHtml.AppendLine("  <summary>[ Содержание статьи ]</summary>");
            tocHtml.AppendLine("  <ul>");
            foreach (var entry in note.Toc)
            {
                var cls = entry.Level == 3 ? " class=\"toc-h3\"" : "";
                tocHtml.AppendLine($"    <li{cls}><a href=\"#{entry.Id}\">{WebUtility.HtmlEncode(entry.Text)}</a></li>");
            }
            tocHtml.AppendLine("  </ul>");
            tocHtml.AppendLine("</details>");
        }

        var tagsHtml = new StringBuilder();
        if (note.Tags.Count > 0)
        {
            tagsHtml.Append("<div class=\"tag-list\">");
            foreach (var tag in note.Tags)
                tagsHtml.Append($"<span class=\"tag-chip\">#{WebUtility.HtmlEncode(tag)}</span>");
            tagsHtml.Append("</div>");
        }

        // Connections panel (Backlinks + Outgoing + Local Obsidian Graph)
        var backlinksHtml = new StringBuilder();
        if (note.Backlinks.Count > 0)
        {
            backlinksHtml.AppendLine("<ul>");
            foreach (var bl in note.Backlinks.OrderBy(x => x))
            {
                if (bySlug.TryGetValue(bl, out var src))
                    backlinksHtml.AppendLine($"  <li><a href=\"{rootPrefix}{src.Url}\" class=\"wikilink\">{WebUtility.HtmlEncode(src.Title)}</a></li>");
            }
            backlinksHtml.AppendLine("</ul>");
        }
        else
        {
            backlinksHtml.AppendLine("<p style=\"font-size:12.5px;color:#666;margin:0;\">Пока нет входящих ссылок из других статей.</p>");
        }

        var outgoingHtml = new StringBuilder();
        if (note.OutgoingLinks.Count > 0)
        {
            outgoingHtml.AppendLine("<h3 style=\"margin-top:12px;\">Упомянуто в статье:</h3><ul>");
            foreach (var ol in note.OutgoingLinks.OrderBy(x => x))
            {
                if (bySlug.TryGetValue(ol, out var tgt))
                    outgoingHtml.AppendLine($"  <li><a href=\"{rootPrefix}{tgt.Url}\" class=\"wikilink\">{WebUtility.HtmlEncode(tgt.ShortTitle)}</a></li>");
            }
            outgoingHtml.AppendLine("</ul>");
        }

        var pagerHtml = new StringBuilder("<nav class=\"pager\">");
        pagerHtml.Append(prev != null
            ? $"<a href=\"{rootPrefix}{prev.Url}\">← {WebUtility.HtmlEncode(prev.ShortTitle)}</a>"
            : "<span></span>");
        pagerHtml.Append(next != null
            ? $"<a href=\"{rootPrefix}{next.Url}\">{WebUtility.HtmlEncode(next.ShortTitle)} →</a>"
            : "<span></span>");
        pagerHtml.Append("</nav>");

        var mainHtml = $"""
            <div class="breadcrumbs">
              <a href="{rootPrefix}index.html">Главная</a> / <span>{WebUtility.HtmlEncode(secTitle)}</span>
            </div>
            <article>
              <header class="article-header">
                <h1>{WebUtility.HtmlEncode(note.Title)}</h1>
                <div class="article-meta">
                  <span class="meta-badge">Раздел: {WebUtility.HtmlEncode(secTitle)}</span>
                  <span class="meta-badge">Чтение: ~{WebUtility.HtmlEncode(note.ReadTime)}</span>
                  <label class="read-toggle-label">
                    <input type="checkbox" id="note-read-checkbox" data-note-id="{note.Slug}">
                    <span>Отметить прочитанной</span>
                  </label>
                </div>
                {logosHtml}
              </header>
              {tocHtml}
              <div class="article-body">
                {note.HtmlBody}
              </div>
              {tagsHtml}
              <section class="connections-grid">
                <div class="conn-panel">
                  <h3>Сюда ссылаются (Backlinks):</h3>
                  {backlinksHtml}
                  {outgoingHtml}
                </div>
                <div class="conn-panel">
                  <h3>Локальный граф связей (<a href="{rootPrefix}graph.html">полный граф ↗</a>)</h3>
                  <div class="local-graph-wrap">
                    <canvas id="local-graph-canvas" data-note-id="{note.Slug}"></canvas>
                  </div>
                </div>
              </section>
              {pagerHtml}
            </article>
            """;

        var sidebar = BuildSidebarHtml(articles, note.Slug, rootPrefix);
        return BuildShellHtml(note.Title, rootPrefix, note.Slug, sidebar, mainHtml);
    }

    static string RenderRootPage(NoteDoc rootDoc, string bodyHtml, List<NoteDoc> articles)
    {
        var mainHtml = $"""
            <article>
              <header class="article-header">
                <h1>{WebUtility.HtmlEncode(rootDoc.Title)}</h1>
                <div class="article-meta">
                  <span class="meta-badge">Репозиторий: <a href="{RepoUrl}" target="_blank" rel="noopener">P4r4cosm/library_knowledge</a></span>
                  <span class="meta-badge">Стек: .NET 10 / Blazor / PostgreSQL / MS SQL / OpenShift</span>
                </div>
              </header>
              <div class="article-body">
                {bodyHtml}
              </div>
            </article>
            """;
        var sidebar = BuildSidebarHtml(articles, rootDoc.Slug, "");
        return BuildShellHtml(rootDoc.Title, "", rootDoc.Slug, sidebar, mainHtml);
    }

    static string BuildHomeStatsBar(List<NoteDoc> articles)
    {
        var totalEdges = articles.Sum(a => a.OutgoingLinks.Count);
        return $"""
            <div class="table-wrap">
              <table class="stats-table">
                <tbody>
                  <tr>
                    <th>Статей</th>
                    <td><b>{articles.Count}</b></td>
                    <th>Связей в графе</th>
                    <td><b>{totalEdges}</b></td>
                    <th>Прочитано</th>
                    <td><b id="home-progress-text">0 из {articles.Count} (0%)</b></td>
                    <td><a href="graph.html"><b>[ Открыть граф -&gt; ]</b></a></td>
                  </tr>
                </tbody>
              </table>
            </div>
            """;
    }

    static string BuildHomeDirectoryGrid(List<NoteDoc> articles)
    {
        var sb = new StringBuilder("<div class=\"dir-grid\">");
        foreach (var sec in Sections.Values.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var items = articles.Where(a => a.Section == sec.Key).ToList();
            if (items.Count == 0) continue;

            sb.AppendLine("<div class=\"dir-box\">");
            sb.AppendLine("  <div class=\"dir-box-head\">");
            sb.AppendLine($"    <h3>{WebUtility.HtmlEncode(sec.Title)}</h3>");
            sb.AppendLine("    <div class=\"dir-box-logos\">");
            foreach (var logo in sec.DefaultLogos)
                sb.AppendLine($"      <img src=\"assets/logos/{logo}.svg\" alt=\"{logo}\">");
            sb.AppendLine("    </div>");
            sb.AppendLine("  </div>");
            sb.AppendLine("  <ul>");
            foreach (var item in items)
                sb.AppendLine($"    <li><a href=\"{item.Url}\">{WebUtility.HtmlEncode(item.ShortTitle)}</a></li>");
            sb.AppendLine("  </ul>");
            sb.AppendLine("</div>");
        }
        sb.AppendLine("</div>");
        return sb.ToString();
    }

    static string RenderGraphPage(List<NoteDoc> articles)
    {
        var mainHtml = """
            <header class="article-header">
              <h1>Граф связей между статьями</h1>
              <div class="article-meta">
                <span class="meta-badge">Клик по узлу — карточка и подсветка связей · Повторный клик — переход к статье</span>
                <span class="meta-badge">Зелёная обводка — отмечено прочитанным</span>
              </div>
            </header>
            <div class="graph-controls">
              <input type="search" id="graph-filter-input" class="graph-filter-input" placeholder="Фильтр узлов...">
              <button type="button" id="graph-zoom-in" class="graph-btn">[ + ]</button>
              <button type="button" id="graph-zoom-out" class="graph-btn">[ - ]</button>
              <button type="button" id="graph-reset" class="graph-btn">[ Вписать ]</button>
              <button type="button" id="graph-labels-toggle" class="graph-btn">[ Подписи: вкл ]</button>
            </div>
            <div class="global-graph-stage">
              <canvas id="global-graph-canvas"></canvas>
              <div id="graph-inspector" class="graph-inspector"></div>
            </div>
            <div id="graph-legend" class="graph-legend"></div>
            """;

        var sidebar = BuildSidebarHtml(articles, "graph", "");
        return BuildShellHtml("Граф связей", "", "graph", sidebar, mainHtml);
    }

    static void WriteGraphJson(string outDir, List<NoteDoc> articles, Dictionary<string, NoteDoc> bySlug)
    {
        var nodes = articles.Select(a =>
        {
            var sec = Sections.TryGetValue(a.Section, out var s)
                ? s
                : new SectionInfo(a.Section, a.Section, a.Section, "#1a355b", []);
            return new
            {
                id = a.Slug,
                title = a.Title,
                shortTitle = a.ShortTitle,
                section = a.Section,
                sectionTitle = sec.ShortTitle,
                color = sec.Color,
                url = a.Url,
                summary = a.Summary,
                degree = a.OutgoingLinks.Count + a.Backlinks.Count
            };
        }).ToList();

        var seenEdges = new HashSet<string>();
        var edges = new List<object>();
        foreach (var a in articles)
        {
            foreach (var target in a.OutgoingLinks)
            {
                if (!bySlug.TryGetValue(target, out var tgt) || tgt.IsRootPage) continue;
                var key = string.CompareOrdinal(a.Slug, target) < 0 ? $"{a.Slug}|{target}" : $"{target}|{a.Slug}";
                if (seenEdges.Add(key))
                    edges.Add(new { source = a.Slug, target });
            }
        }

        var jsonOpts = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };
        File.WriteAllText(
            Path.Combine(outDir, "graph.json"),
            JsonSerializer.Serialize(new { nodes, edges }, jsonOpts),
            Encoding.UTF8);
    }

    static void WriteSearchIndexJson(string outDir, List<NoteDoc> articles)
    {
        var items = articles.Select(a =>
        {
            var secTitle = Sections.TryGetValue(a.Section, out var s) ? s.ShortTitle : a.Section;
            var snippet = a.PlainText.Length > 1800 ? a.PlainText[..1800] : a.PlainText;
            return new
            {
                id = a.Slug,
                title = a.Title,
                sectionTitle = secTitle,
                url = a.Url,
                summary = a.Summary,
                tags = a.Tags,
                text = snippet
            };
        }).ToList();

        var jsonOpts = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };
        File.WriteAllText(
            Path.Combine(outDir, "search-index.json"),
            JsonSerializer.Serialize(items, jsonOpts),
            Encoding.UTF8);
    }

    static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }
}
