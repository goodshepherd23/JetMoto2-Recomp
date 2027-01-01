// JetMoto2(.exe) - first-run builder and launcher for Jet Moto 2 Recompiled.
//
// Contains no game code. On first run it recompiles the game from the disc
// image in disc/ with the bundled RecompOne sources and builds it; after that
// it just starts build/JetMoto2Recomp (with .exe on Windows).
//
//   JetMoto2            play (build first if needed)
//   JetMoto2 --rebuild  force a recompile + build, then play
//   JetMoto2 --check    print setup details and exit, no disc needed
//
// The first run needs the disc image. When it is not already in disc/, a
// native file dialog opens and the chosen dump is linked in (tracks are
// symlinked beside the game on macOS and Linux, copied on Windows).
//
// The kit's version.txt is copied to build/.kit-version after a successful
// build. When an update brings a different version.txt (or the stamp is
// missing, as in builds made before v0.1.2), the game is rebuilt automatically
// so fixes in the new kit actually reach the exe.
//
// Building needs the .NET 10 SDK. If the machine has none, setup downloads
// Microsoft's into dotnet-sdk/ here (fixed version, checked against its
// SHA-512); nothing is installed. The game then runs on it too. Windows gets
// a zip, macOS and Linux a gzipped tar.
//
// Everything setup says goes to its window, to setup.log and to stdout. On
// Windows that window is one setup opens itself (game launchers capture
// stdout, and before v0.1.7 that left the window blank); on macOS and Linux
// output goes to the terminal, or only to setup.log when there is none.
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

const string SdkVersion = "10.0.405";
// SHA-512 of the SDK archive for each runtime identifier the kit supports
const string SdkShaWinX64 = "0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282";
const string SdkShaLinuxX64 = "04194d97c08e371b9a91fa0617ad23dc6b228d3f7c776201c01af1433d569f95f3f30c88c6617c3bbc70f54eb8b4c4333a8b02bdb3ec80fb684dce54e2a37da5";
const string SdkShaOsxX64 = "7bfabbb3225bf94932bbc22e2bd736b4198c4411845de25e0f20c890acc018d3748932e243110a378d328e4fef46869e484d74078b180fbf596f5ded22db77e5";
const string SdkShaOsxArm64 = "4930fde3d05c805ea811953d18fdad639dc5b06d865a24a5cbfa19552ec136b5cd30795d73c9cac5df4ec7e3f8c9236df154d2edb3ee3adbee0156f674cf4543";

const string CueName = "Jet Moto 2 - Championship Edition (USA).cue";

var root = AppContext.BaseDirectory;
var win = OperatingSystem.IsWindows();
// inside a macOS .app bundle the executable sits in Contents/MacOS and the
// kit in Contents/Resources; elsewhere the launcher sits in the kit itself
string? bundle = null;
if (!win)
{
    var resources = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources"));
    if (File.Exists(Path.Combine(resources, "JetMoto2Recomp.csproj")))
    {
        root = resources;
        bundle = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
    }
}
// dotnet, the recompiler and the game all build apphosts: .exe on Windows, no suffix elsewhere
var exeSuffix = win ? ".exe" : "";
// Windows kits ship x64 binaries; ARM Windows runs them through emulation
var rid = win ? "win-x64" : RuntimeInformation.RuntimeIdentifier;
if (rid != "win-x64" && rid != "linux-x64" && rid != "osx-x64" && rid != "osx-arm64")
{
    Console.WriteLine($"Jet Moto 2 Recompiled has no build for {rid}.");
    Console.WriteLine("Supported: Windows x64, Linux x64, macOS x64, macOS arm64.");
    return 1;
}
var game = Path.Combine(root, "build", "JetMoto2Recomp" + exeSuffix);
var cue = Path.Combine(root, "disc", CueName);
var rebuild = args.Contains("--rebuild", StringComparer.OrdinalIgnoreCase);
var kitVersion = ReadText(Path.Combine(root, "version.txt"));
var stampPath = Path.Combine(root, "build", ".kit-version");
var sdkDir = Path.Combine(root, "dotnet-sdk");
var sdkDotnet = Path.Combine(sdkDir, "dotnet" + exeSuffix);
var dotnet = "dotnet";
var sdkUrl = $"https://builds.dotnet.microsoft.com/dotnet/Sdk/{SdkVersion}/dotnet-sdk-{SdkVersion}-{rid}{SdkArchiveExt(rid)}";
TextWriter? window = null;
TextReader? keys = null;
StreamWriter? setupLog = null;
var sayLock = new object();
var outdated = File.Exists(game) && kitVersion != null && ReadText(stampPath) != kitVersion;

if (args.Contains("--check", StringComparer.OrdinalIgnoreCase)) return Check();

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
        Say("Your settings, cheats and memory cards in build/ are kept.");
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
        Say("Run this program with --rebuild to try again. Press Enter to continue.");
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

// the game finds disc/ beside its build folder on its own
var start = new ProcessStartInfo(game) { WorkingDirectory = Path.GetDirectoryName(game)!, UseShellExecute = false };
if (File.Exists(sdkDotnet)) start.Environment["DOTNET_ROOT"] = sdkDir;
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

int Check()
{
    Console.WriteLine("Jet Moto 2 Recompiled setup check");
    Console.WriteLine($"  kit version:  {kitVersion ?? "(version.txt not found)"}");
    Console.WriteLine($"  platform:     {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} ({rid})");
    if (bundle != null) Console.WriteLine($"  app bundle:   {bundle}");
    Console.WriteLine($"  sdk archive:  .NET {SdkVersion} {rid}{SdkArchiveExt(rid)}");
    if (File.Exists(sdkDotnet))
    {
        string version;
        try
        {
            var psi = new ProcessStartInfo(sdkDotnet, "--version") { UseShellExecute = false, RedirectStandardOutput = true };
            using var proc = Process.Start(psi)!;
            version = proc.StandardOutput.ReadToEnd().Trim();
            if (!proc.WaitForExit(5000)) version += " (did not exit)";
        }
        catch (Exception e)
        {
            version = $"present but does not run: {e.Message}";
        }
        Console.WriteLine($"  bundled sdk:  {version}");
    }
    else
    {
        Console.WriteLine("  bundled sdk:  not downloaded yet");
    }
    Console.WriteLine($"  game:         {(File.Exists(game) ? "built: " + game : "not built yet (" + game + ")")}");
    Console.WriteLine($"  disc:         {(File.Exists(cue) ? "found: " + cue : "missing (" + cue + ")")}");
    return 0;
}

bool Build()
{
    Say("Jet Moto 2 Recompiled - first-run setup");
    Say("This recompiles the game from your own disc image. It takes a few minutes.");
    Say("Leave this window open. The game starts by itself when setup is done.");
    Say();

    if (!File.Exists(cue) && !ChooseDisc())
    {
        if (bundle != null)
        {
            Say("Disc image not found. In Finder, right-click");
            Say("  Jet Moto 2 Recompiled.app");
            Say("and choose Show Package Contents, then copy your dump of");
            Say("  Jet Moto 2 - Championship Edition (USA)   [SCUS-94167, 17 tracks]");
            Say("into Contents/Resources/disc, keeping the Redump file names.");
        }
        else
        {
            Say("Disc image not found. Copy your dump of");
            Say("  Jet Moto 2 - Championship Edition (USA)   [SCUS-94167, 17 tracks]");
            Say("into this folder, keeping the Redump file names:");
            Say($"  {Path.Combine(root, "disc")}");
        }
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
               Path.Combine(recompiler, "bin", "Release", "net10.0", "recompone" + exeSuffix),
               Path.Combine(root, "config", "JetMoto2.json"))
           && ApplyFixups()
           && Step("3/3  Building the game", dotnet, "build", Path.Combine(root, "JetMoto2Recomp.csproj"),
               "-c", "Release", "-o", Path.Combine(root, "build"), "--nologo", "-v", "q")
           && File.Exists(game);
}

// Ask for the disc in a native file dialog and link the pick into disc/.
bool ChooseDisc()
{
    Say("No disc image found. A file dialog opens next; pick the cue file of your");
    Say("  Jet Moto 2 - Championship Edition (USA)   [SCUS-94167, 17 tracks]");
    Say("dump. If no dialog appears, there is no desktop session to show one.");
    var picked = PickDisc();
    if (picked == null)
    {
        Say("No disc was selected.");
        return false;
    }
    if (!File.Exists(picked) || !picked.EndsWith(".cue", StringComparison.OrdinalIgnoreCase))
    {
        Say($"   {picked} is not a cue file.");
        return false;
    }
    return LinkDisc(picked);
}

// One native open-file dialog per platform. Returns the picked path, or null
// when the dialog is unavailable or canceled.
string? PickDisc()
{
    if (OperatingSystem.IsMacOS())
        return RunDialog("osascript", "-e",
            "POSIX path of (choose file with prompt \"Select your dump of Jet Moto 2 - Championship Edition (USA)\" of type {\"cue\"})");
    if (win)
        return RunDialog("powershell", "-NoProfile", "-STA", "-Command", """
            Add-Type -AssemblyName System.Windows.Forms
            $d = New-Object System.Windows.Forms.OpenFileDialog
            $d.Filter = 'Cue sheets (*.cue)|*.cue'
            $d.Title = 'Select your Jet Moto 2 disc image'
            if ($d.ShowDialog() -eq 'OK') { $d.FileName }
            """);
    var zenity = RunDialog("zenity", "--file-selection", "--title=Select your Jet Moto 2 disc image");
    if (zenity != null) return zenity;
    return RunDialog("kdialog", "--getopenfilename", ".", "*.cue");
}

string? RunDialog(string exe, params string[] arguments)
{
    try
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        proc.ErrorDataReceived += (_, _) => { };
        proc.BeginErrorReadLine();
        // the dialog blocks this until it is answered
        var output = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        output = output.Trim();
        return proc.ExitCode == 0 && output.Length > 0 ? output.Split('\n', 2)[0].Trim() : null;
    }
    catch
    {
        return null;
    }
}

// Copy the picked cue in under the name the config expects and put its tracks
// beside it: symlinked on macOS and Linux (instant, the dump stays where the
// player chose it), copied on Windows (symlinks need privileges there).
bool LinkDisc(string picked)
{
    var discDir = Path.Combine(root, "disc");
    try
    {
        Directory.CreateDirectory(discDir);
        var pickedDir = Path.GetDirectoryName(Path.GetFullPath(picked))!;
        File.Copy(picked, cue, overwrite: true);
        var entries = File.ReadLines(cue)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("FILE \"", StringComparison.OrdinalIgnoreCase) && l.LastIndexOf('"') > 6)
            .Select(l => l[6..l.LastIndexOf('"')])
            .ToList();
        if (entries.Count == 0)
        {
            Say("   the selected cue lists no track files.");
            return false;
        }
        if (win) Say($"   copying its {entries.Count} track files into {discDir} (about 700 MB)");
        foreach (var entry in entries)
        {
            var target = Path.Combine(discDir, entry);
            if (File.Exists(target)) continue;
            var source = Path.Combine(pickedDir, entry);
            if (!File.Exists(source))
            {
                Say($"   the selected disc image is incomplete: {entry} is missing next to the cue.");
                return false;
            }
            if (win) File.Copy(source, target);
            else File.CreateSymbolicLink(target, Path.GetFullPath(source));
        }
        Say($"   disc image: {picked}");
        return true;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
    {
        Say($"   the selected disc could not be set up: {e.Message}");
        return false;
    }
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
    while (!proc.WaitForExit(1000)) SetTitle($"Jet Moto 2 setup - {title.Replace("  ", " ")} ({clock.Elapsed:m\\:ss})");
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

// The SDK setup downloaded earlier, or one installed on the machine.
bool FindSdk()
{
    foreach (var exe in new[] { sdkDotnet, "dotnet" })
    {
        if (exe == sdkDotnet && !File.Exists(sdkDotnet)) continue;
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
    Say("Setup needs Microsoft's .NET 10 SDK to build the game, and this machine doesn't have it.");
    Say($"Downloading it into {sdkDir}");
    Say("(about 300 MB, 800 MB unpacked; nothing is installed)");
    var archive = sdkDir + SdkArchiveExt(rid);
    var unpack = sdkDir + ".unpack";
    try
    {
        for (var attempt = 1;; attempt++)
        {
            try
            {
                Fetch(archive);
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
        using (var f = File.OpenRead(archive)) hash = Convert.ToHexStringLower(SHA512.HashData(f));
        if (hash != SdkSha512(rid))
        {
            Say("   the download is damaged or was changed on the way (wrong checksum), so it was not used.");
            Say("   Start the game again to retry.");
            return false;
        }

        Say("   unpacking (this can take a few minutes)");
        SetTitle("Jet Moto 2 setup - unpacking the .NET SDK");
        if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
        // the zip extractor creates this itself; the tar one does not
        Directory.CreateDirectory(unpack);
        if (win)
        {
            ZipFile.ExtractToDirectory(archive, unpack);
        }
        else
        {
            // macOS and Linux ship the SDK as a gzipped tar
            using var compressed = File.OpenRead(archive);
            using var gz = new GZipStream(compressed, CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, unpack, overwriteFiles: true);
            MakeExecutable(Path.Combine(unpack, "dotnet"));
        }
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
            File.Delete(archive);
            if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
        }
        catch
        {
            // leftovers are replaced next time
        }
    }

    if (FindSdk()) return true;
    Say("The downloaded .NET SDK does not run on this machine. Install it yourself from");
    Say("https://dotnet.microsoft.com/download/dotnet/10.0 and start the game again.");
    return false;
}

void MakeExecutable(string path)
{
    if (win || !File.Exists(path)) return;
    File.SetUnixFileMode(path,
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
}

void Fetch(string path)
{
    // the timeout covers connecting; each read has its own below
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    using var response = http.GetAsync(sdkUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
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
        SetTitle($"Jet Moto 2 setup - downloading the .NET SDK ({percent}%)");
        if (percent / 10 == shown) continue;
        shown = percent / 10;
        Say($"   {percent}%");
    }
    if (total != 0 && done != total) throw new IOException("the connection closed early");
}

// Keep the build self-contained: no telemetry, no developer certificate, no
// PATH edits, and no build servers left running that lock dotnet-sdk/.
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
// launcher, Console.WriteLine would never reach it. Windows only; elsewhere
// output goes to the terminal, or to setup.log when there is none.
void OpenWindow()
{
    if (!win) return;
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

// Console.Title is a no-op on macOS and Linux; setting it can throw on some
// runtimes, so keep it best-effort everywhere
void SetTitle(string text)
{
    try
    {
        Console.Title = text;
    }
    catch
    {
        // cosmetic only
    }
}

string SdkArchiveExt(string r) => r == "win-x64" ? ".zip" : ".tar.gz";

string SdkSha512(string r) => r switch
{
    "linux-x64" => SdkShaLinuxX64,
    "osx-x64" => SdkShaOsxX64,
    "osx-arm64" => SdkShaOsxArm64,
    _ => SdkShaWinX64,
};

[DllImport("kernel32.dll")]
static extern bool AllocConsole();

[DllImport("kernel32.dll")]
static extern bool SetConsoleOutputCP(uint codePage);

[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
