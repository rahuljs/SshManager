using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

// Answers SSH Manager's read-only probes with made-up data. It never opens a network connection:
// "ssh -G" (config parsing only) goes to the real ssh, everything unknown fails.
Console.OutputEncoding = new UTF8Encoding(false);
if (args.Contains("-G"))
{
    var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe")) { UseShellExecute = false };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    p.WaitForExit();
    return p.ExitCode;
}

int f = Array.IndexOf(args, "-F");
if (f < 0 || f + 2 >= args.Length) return Fail("demo ssh: unsupported call");
var alias = args[f + 2];
var command = string.Join(' ', args[(f + 3)..]);

if (command == "sh -s")
{
    var script = Console.In.ReadToEnd();
    Say("OS_FAMILY=Linux");
    if (script.Contains("echo \"LOAD=")) Say(Health(alias));
    else if (script.Contains("emit()")) Say(Sites(alias));
    else if (script.Contains("printf 'PWD")) Say(Listing(Regex.Match(script, @"cd -- '?([^'\s]+)").Groups[1].Value));
    return 0;
}
if (Regex.Match(command, @"echo ([A-Za-z0-9+/=]+) \| base64") is { Success: true } m)
{
    var body = Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value));
    Say(body.Contains("git status")
        ? "## main...origin/main\n M resources/views/checkout.blade.php\n?? public/images/spring-sale.webp"
        : body.Contains("git log")
        ? "a41c9e2 Add gift cards to checkout\n7be03d1 Speed up product search\n19f5c80 Fix tax rounding on refunds\nd02ab64 Update shipping rates\n5c7e913 Add wishlist page"
        : body.Contains("optimize:clear")
        ? "\n   INFO  Clearing cached bootstrap files.\n\n  config ......................... 1.42ms DONE\n  cache .......................... 6.08ms DONE\n  compiled ....................... 0.97ms DONE\n  events ......................... 0.64ms DONE\n  routes ......................... 0.71ms DONE\n  views .......................... 9.35ms DONE"
        : "done");
    return 0;
}
return Fail("demo ssh: unsupported command");

static void Say(string s) => Console.Out.Write(s.Replace("\r\n", "\n") + "\n");
static int Fail(string s) { Console.Error.WriteLine(s); return 255; }

static string Health(string alias)
{
    // uptime days, load, cpus, memory used %, fullest disk %, failed service, updates (security, other)
    var (days, load, cpus, mem, disk, failed, sec, other) = alias switch
    {
        "api-prod" => (112, 1.10, 8, 58, 47, "", 0, 0),
        "mail-prod" => (203, 0.42, 2, 71, 96, "", 0, 4),
        "shop-staging" => (9, 0.35, 2, 49, 63, "queue-worker.service", 0, 0),
        "blog-staging" => (31, 0.08, 1, 37, 22, "", 0, 3),
        "bakery-site" => (64, 0.51, 2, 55, 88, "", 0, 0),
        "backup-box" => (340, 0.12, 4, 28, 74, "", 0, 0),
        _ => (46, 0.86, 4, 62, 41, "", 2, 3),
    };
    long total = 8_000_000;
    var sb = new StringBuilder();
    sb.Append($"UP={days * 86400L + 15120}\nLOAD={load.ToString(System.Globalization.CultureInfo.InvariantCulture)}\nCPUS={cpus}\nMEM={total}|{total * (100 - mem) / 100}\nDISK={disk}|/\n");
    sb.Append($"FAILED={(failed.Length > 0 ? 1 : 0)}\n");
    if (failed.Length > 0) sb.Append($"FAILEDNAME={failed}\n");
    sb.Append("PM=apt\n");
    for (int i = 0; i < sec; i++) sb.Append($"APT=demo-lib{i}/noble-security 1.2.4 amd64 [upgradable from: 1.2.3]\n");
    for (int i = 0; i < other; i++) sb.Append($"APT=demo-tool{i}/noble-updates 2.0.1 amd64 [upgradable from: 2.0.0]\n");
    return sb.ToString();
}

static string Sites(string alias) => alias switch
{
    "shop-prod" => """
        SITE	shop.example.com	/var/www/shop	git,laravel,composer,node	nginx	deploy
        SITE	admin.example.com	/var/www/admin	git,laravel,composer	nginx	deploy
        SITE	help.example.com	/var/www/help	wordpress	nginx	www-data
        """,
    "blog-staging" => """
        SITE	blog.example.net	/var/www/blog	git,wordpress	nginx	deploy
        SITE	docs.example.net	/var/www/docs	git,node	nginx	deploy
        """,
    "bakery-site" => """
        SITE	bakery.example.org	/home/bakery/public_html	wordpress	cpanel	bakery
        SITE	orders.example.org	/home/bakery/orders	laravel,composer	cpanel	bakery
        """,
    _ => "",
};

static string Listing(string folder)
{
    string[] dirs = [".git", "app", "bootstrap", "config", "database", "public", "resources", "routes", "storage", "tests", "vendor"];
    (string Name, int Size)[] files = [(".env.example", 1131), ("artisan", 425), ("composer.json", 2380), ("composer.lock", 318204), ("package.json", 614), ("README.md", 3902), ("vite.config.js", 409)];
    var sb = new StringBuilder($"PWD\t{folder}\n");
    int day = 1;
    foreach (var d in dirs) sb.Append($"F\td\td\t4096\t2026-03-{++day:00} 10:24\tdeploy\t{d}\n");
    foreach (var (n, s) in files) sb.Append($"F\tf\tf\t{s}\t2026-03-{++day:00} 16:05\tdeploy\t{n}\n");
    return sb.ToString();
}
