// JetMoto2.exe - first-run builder and launcher for Jet Moto 2 Recompiled.
//
// Contains no game code. On first run it recompiles the game from the disc
// image in disc\ with the bundled RecompOne sources and builds it; after that
// it just starts build\JetMoto2Recomp.exe.
//
//   JetMoto2.exe            play (build first if needed)
//   JetMoto2.exe --rebuild  force a recompile + build, then play
//
// The kit's version.txt is copied to build\.kit-version after a successful
// build. When an update brings a different version.txt (or the stamp is
// missing, as in builds made before v0.1.2), the game is rebuilt automatically
// so fixes in the new kit actually reach the exe.
//
// Building needs the .NET 10 SDK. If the PC has none, setup downloads
// Microsoft's into dotnet-sdk\ here (fixed version, checked against its
// SHA-512); nothing is installed on the PC. The game then runs on it too.
//
// Everything setup says goes to its window, to setup.log and to stdout. Game
// launchers capture stdout, and before v0.1.7 that left the window blank.
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

const string SdkVersion = "10.0.405";
const string SdkSha512 = "0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282";
const string SdkUrl = $"https://builds.dotnet.microsoft.com/dotnet/Sdk/{SdkVersion}/dotnet-sdk-{SdkVersion}-win-x64.zip";

const string CueName = "Jet Moto 2 - Championship Edition (USA).cue";

var root = AppContext.BaseDirectory;
var game = Path.Combine(root, "build", "JetMoto2Recomp.exe");
var cue = Path.Combine(root, "disc", CueName);
var rebuild = args.Contains("--rebuild", StringComparer.OrdinalIgnoreCase);
var kitVersion = ReadText(Path.Combine(root, "version.txt"));
var stampPath = Path.Combine(root, "build", ".kit-version");
var sdkDir = Path.Combine(root, "dotnet-sdk");
var dotnet = "dotnet";
TextWriter? window = null;
TextReader? keys = null;
StreamWriter? setupLog = null;
var sayLock = new object();
var outdated = File.Exists(game) && kitVersion != null && ReadText(stampPath) != kitVersion;

if (rebuild || outdated || !File.Exists(game))
{
    OpenWindow();
    // Play pressed again while setup is still going: two builds would fight over the same files
    using var single = new Mutex(false, "JetMoto2Setup-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant())))[..16]);
    bool alone;
    try
    {
        alone = single.WaitOne(0);
    }
    catch (AbandonedMutexException)
    {
        alone = true;
    }

    if (!alone)
    {
        Say("Setup is already running in another window. Please let that one finish.");
        Say("Press Enter to close this one.");
        WaitForEnter();
        return 1;
    }

    try
    {
        setupLog = new StreamWriter(Path.Combine(root, "setup.log"), false) { AutoFlush = true };
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Say($"Can't write to {root}");
        Say(e.Message);
        Say("Move the game to a folder you can write to. Press Enter to close.");
        WaitForEnter();
        return 1;
    }
    if (outdated && !rebuild)
    {
        Say($"Updated to {kitVersion}: rebuilding the game so the update takes effect.");
        Say("Your settings, cheats and memory cards in build\\ are kept.");
        Say();
    }

    bool built;
    try
    {
        built = Build();
    }
    catch (Exception e)
    {
        Say();
        Say($"Setup stopped: {e.Message}");
        setupLog.WriteLine(e);
        built = false;
    }

    if (built)
    {
        if (kitVersion != null) File.WriteAllText(stampPath, kitVersion);
    }
    else if (outdated && !rebuild && File.Exists(game))
    {
        // an update shouldn't lock anyone out of a build that worked
        Say();
        Say("The rebuild did not finish, so the previous build will start instead.");
        Say("Run JetMoto2.exe --rebuild to try again. Press Enter to continue.");
        WaitForEnter();
    }
    else
    {
        Say();
        Say("Setup did not finish. The details are in setup.log. Press Enter to close.");
        WaitForEnter();
        return 1;
    }

    setupLog.Dispose();
    setupLog = null;
}

// the game finds disc\ beside its build folder on its own
var start = new ProcessStartInfo(game) { WorkingDirectory = Path.GetDirectoryName(game)!, UseShellExecute = false };
if (File.Exists(Path.Combine(sdkDir, "dotnet.exe"))) start.Environment["DOTNET_ROOT"] = sdkDir;
using var p = Process.Start(start);
try
{
    if (p != null) p.PriorityClass = ProcessPriorityClass.High;
}
catch
{
    // priority is a nicety
}

return 0;

bool Build()
{
    Say("Jet Moto 2 Recompiled - first-run setup");
    Say("This recompiles the game from your own disc image. It takes a few minutes.");
    Say("Leave this window open. The game starts by itself when setup is done.");
    Say();

    if (!File.Exists(cue))
    {
        Say("Disc image not found. Copy your dump of");
        Say("  Jet Moto 2 - Championship Edition (USA)   [SCUS-94167, 17 tracks]");
        Say("into this folder, keeping the Redump file names:");
        Say($"  {Path.Combine(root, "disc")}");
        Say($"The cue must be named: {CueName}");
        return false;
    }

    var recompiler = Path.Combine(root, "RecompOne", "RecompOne.Recompiler");
    if (!Directory.Exists(recompiler))
    {
        Say("RecompOne sources are missing. In a git checkout run:");
        Say("  git submodule update --init");
        return false;
    }

    // name missing tracks here; the recompiler would stop with a stack trace
    var missing = File.ReadLines(cue)
        .Select(l => l.Trim())
        .Where(l => l.StartsWith("FILE \"", StringComparison.OrdinalIgnoreCase) && l.LastIndexOf('"') > 6)
        .Select(l => l[6..l.LastIndexOf('"')])
        .Where(f => !File.Exists(Path.Combine(root, "disc", f)))
        .ToList();
    if (missing.Count > 0)
    {
        Say($"The disc image is incomplete. {(missing.Count == 1 ? "This file is" : $"These {missing.Count} files are")} missing from {Path.Combine(root, "disc")}:");
        foreach (var f in missing) Say($"  {f}");
        return false;
    }

    if (!FindSdk() && !DownloadSdk()) return false;

    return Step("1/3  Building the recompiler", dotnet, "build", recompiler, "-c", "Release", "--nologo", "-v", "q")
           && Step("2/3  Recompiling the game from the disc",
               Path.Combine(recompiler, "bin", "Release", "net10.0", "recompone.exe"),
               Path.Combine(root, "config", "JetMoto2.json"))
           && ApplyFixups()
           && Step("3/3  Building the game", dotnet, "build", Path.Combine(root, "JetMoto2Recomp.csproj"),
               "-c", "Release", "-o", Path.Combine(root, "build"), "--nologo", "-v", "q")
           && File.Exists(game);
}

bool Step(string title, string exe, params string[] arguments)
{
    Say($"== {title}");
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (var a in arguments) psi.ArgumentList.Add(a);
    SdkEnvironment(psi);
    using var proc = Process.Start(psi)!;
    var offline = false;
    void Pump(string? line, bool show)
    {
        if (line == null) return;
        if (line.Contains("error NU1301")) offline = true; // NuGet can't reach its server
        if (show) Say("   " + line);
        else lock (sayLock) setupLog!.WriteLine(line);
    }

    // the recompiler is chatty; keep the console to errors and its own summary lines
    proc.OutputDataReceived += (_, e) => Pump(e.Data, e.Data != null && (e.Data.Contains("error", StringComparison.OrdinalIgnoreCase) && !e.Data.Contains(" 0 Error(s)") || e.Data.StartsWith("[RecompOne]")));
    proc.ErrorDataReceived += (_, e) => Pump(e.Data, true);
    proc.BeginOutputReadLine();
    proc.BeginErrorReadLine();
    // some steps are quiet for a minute or more; the title shows setup is alive
    var clock = Stopwatch.StartNew();
    while (!proc.WaitForExit(1000)) Console.Title = $"Jet Moto 2 setup - {title.Replace("  ", " ")} ({clock.Elapsed:m\\:ss})";
    proc.WaitForExit();
    if (proc.ExitCode == 0) return true;
    Say($"   failed with exit code {proc.ExitCode}; details are in setup.log");
    if (offline) Say("   The build downloads a few packages from nuget.org. Check your internet connection and start the game again.");
    return false;
}

// config/fixups.json: single-statement edits to the recompiler output that
// RecompOne's whole-function patches can't express. Same rules as
// tools/apply_fixups.py: replace the first `find` just after `after`.
bool ApplyFixups()
{
    var fixups = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "config", "fixups.json")));
    foreach (var f in fixups.RootElement.EnumerateArray())
    {
        string Get(string name) => f.GetProperty(name).GetString()!;
        var path = Path.Combine(root, "generated", Get("file"));
        var text = File.ReadAllText(path);
        if (text.Contains(Get("replace"))) continue;
        var anchor = text.IndexOf(Get("after"), StringComparison.Ordinal);
        var at = anchor < 0 ? -1 : text.IndexOf(Get("find"), anchor, StringComparison.Ordinal);
        if (at < 0 || at - anchor > 200)
        {
            Say($"   fixup not found in {Get("file")}: {Get("after")} ... {Get("find")}");
            return false;
        }
        File.WriteAllText(path, text[..at] + Get("replace") + text[(at + Get("find").Length)..]);
    }
    return true;
}

static string? ReadText(string path)
{
    try
    {
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }
    catch
    {
        return null;
    }
}

// The SDK setup downloaded earlier, or one installed on the PC.
bool FindSdk()
{
    var own = Path.Combine(sdkDir, "dotnet.exe");
    foreach (var exe in new[] { own, "dotnet" })
    {
        if (exe == own && !File.Exists(own)) continue;
        try
        {
            var psi = new ProcessStartInfo(exe, "--list-sdks") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var proc = Process.Start(psi)!;
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();
            var text = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            // "10.0.405 [C:\Program Files\dotnet\sdk]"; previews have a dash in the version
            if (!text.Split('\n').Any(l => l.StartsWith("10.") && !l.Split(' ')[0].Contains('-'))) continue;
            dotnet = exe;
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // not installed
        }
    }
    return false;
}

bool DownloadSdk()
{
    Say("Setup needs Microsoft's .NET 10 SDK to build the game, and this PC doesn't have it.");
    Say($"Downloading it into {sdkDir}");
    Say("(about 300 MB, 800 MB unpacked; nothing is installed on the PC)");
    var zip = sdkDir + ".zip";
    var unpack = sdkDir + ".unpack";
    try
    {
        for (var attempt = 1;; attempt++)
        {
            try
            {
                Fetch(zip);
                break;
            }
            catch (Exception e) when (attempt < 3 && (e is HttpRequestException or IOException or TaskCanceledException))
            {
                Say($"   download interrupted ({e.Message}); trying again");
                Thread.Sleep(3000);
            }
        }

        Say("   checking the download");
        string hash;
        using (var f = File.OpenRead(zip)) hash = Convert.ToHexStringLower(SHA512.HashData(f));
        if (hash != SdkSha512)
        {
            Say("   the download is damaged or was changed on the way (wrong checksum), so it was not used.");
            Say("   Start the game again to retry.");
            return false;
        }

        Say("   unpacking (this can take a few minutes)");
        Console.Title = "Jet Moto 2 setup - unpacking the .NET SDK";
        if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
        ZipFile.ExtractToDirectory(zip, unpack);
        if (Directory.Exists(sdkDir)) Directory.Delete(sdkDir, true);
        Directory.Move(unpack, sdkDir);
    }
    catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or UnauthorizedAccessException)
    {
        Say();
        Say($"The .NET 10 SDK could not be set up: {e.Message}");
        Say("Check your internet connection and free disk space (about 2 GB), then start the game again.");
        Say("Or install the SDK yourself from https://dotnet.microsoft.com/download/dotnet/10.0");
        return false;
    }
    finally
    {
        try
        {
            File.Delete(zip);
            if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
        }
        catch
        {
            // leftovers are replaced next time
        }
    }

    if (FindSdk()) return true;
    Say("The downloaded .NET SDK does not run on this PC. Install it yourself from");
    Say("https://dotnet.microsoft.com/download/dotnet/10.0 and start the game again.");
    return false;
}

void Fetch(string path)
{
    // the timeout covers connecting; each read has its own below
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    using var response = http.GetAsync(SdkUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
    response.EnsureSuccessStatusCode();
    var total = response.Content.Headers.ContentLength ?? 0;
    using var from = response.Content.ReadAsStream();
    using var to = File.Create(path);
    var buffer = new byte[1 << 20];
    long done = 0;
    var shown = 0L;
    while (true)
    {
        using var stall = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var n = from.ReadAsync(buffer, stall.Token).AsTask().GetAwaiter().GetResult();
        if (n == 0) break;
        to.Write(buffer, 0, n);
        done += n;
        if (total == 0) continue;
        var percent = done * 100 / total;
        Console.Title = $"Jet Moto 2 setup - downloading the .NET SDK ({percent}%)";
        if (percent / 10 == shown) continue;
        shown = percent / 10;
        Say($"   {percent}%");
    }
    if (total != 0 && done != total) throw new IOException("the connection closed early");
}

// Keep the build self-contained: no telemetry, no developer certificate, no
// PATH edits, and no build servers left running that lock dotnet-sdk\.
void SdkEnvironment(ProcessStartInfo psi)
{
    psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
    psi.Environment["DOTNET_NOLOGO"] = "1";
    psi.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
    psi.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
    psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
    psi.Environment["UseSharedCompilation"] = "false";
    if (dotnet != "dotnet") psi.Environment["DOTNET_ROOT"] = sdkDir;
}

// A window of our own, written to directly: with stdout captured by a game
// launcher, Console.WriteLine would never reach it.
void OpenWindow()
{
    AllocConsole();
    Console.Title = "Jet Moto 2 Recompiled - setup";
    if (Console.IsOutputRedirected)
    {
        SetConsoleOutputCP(65001);
        var h = CreateFileW("CONOUT$", 0xC0000000, 3, 0, 3, 0, 0);
        if (!h.IsInvalid) window = new StreamWriter(new FileStream(h, FileAccess.Write, 1), new UTF8Encoding(false)) { AutoFlush = true };
    }

    if (Console.IsInputRedirected)
    {
        var h = CreateFileW("CONIN$", 0xC0000000, 3, 0, 3, 0, 0);
        if (!h.IsInvalid) keys = new StreamReader(new FileStream(h, FileAccess.Read, 1));
    }
}

void Say(string text = "")
{
    lock (sayLock)
    {
        window?.WriteLine(text);
        setupLog?.WriteLine(text);
        try
        {
            Console.WriteLine(text);
        }
        catch (IOException)
        {
            // the launcher that captured stdout has closed
        }
    }
}

void WaitForEnter()
{
    if (keys != null) keys.ReadLine();
    else Console.ReadLine();
}

[DllImport("kernel32.dll")]
static extern bool AllocConsole();

[DllImport("kernel32.dll")]
static extern bool SetConsoleOutputCP(uint codePage);

[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
