using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace ModelManager;

record Asset(string Path, bool Managed = false, bool PackInput = false);
record SourceCopy(string Source, string Target, string Hash);
record Run(string Id, int Port, string Model, string Backend, DateTime Started);
class Model
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Backend { get; set; } = "自定义";
    public int Port { get; set; } = 8081;
    public int? ContextTokens { get; set; }
    public bool AutoConfigureGguf { get; set; } = true;
    public string Identity { get; set; } = "";
    public string HealthPath { get; set; } = "/v1/models";
    public string Exe { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string[] Args { get; set; } = [];
    public Dictionary<string, string> Environment { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Config { get; set; } = "";
    public List<Asset> Files { get; set; } = [];
    public List<SourceCopy> Cleanup { get; set; } = [];
    public List<string> DeletePending { get; set; } = [];
    public bool Hidden { get; set; }
    public Run? Run { get; set; }
    public string Error { get; set; } = "";
    public bool Verified { get; set; }
    public bool Shared => Backend == "Ollama 共享";
    public bool Ollama => Shared || Backend == "Ollama 独立";
    public bool Strata => Backend is "Strata" or "PolyStrata";
    public bool Configured => Shared || !string.IsNullOrWhiteSpace(Exe);
}

class Catalog
{
    public string Library { get; set; } = Directory.Exists(@"F:\") ? @"F:\AI\Models" :
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "ModelManager", "Models");
    public List<Model> Models { get; set; } = [];
}

static class Data
{
    public static readonly string Home = System.Environment.GetEnvironmentVariable("LOCAL_MODEL_MANAGER_DATA") ??
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "ModelManager");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public static T? Read<T>(string path) => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : default;
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }
    public static string Db => Path.Combine(Home, "library.json");
    public static string RunDir(string id) => Path.Combine(Home, "runs", id);
    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public static bool Under(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    public static void CheckPlain(string path)
    {
        for (string? probe = Path.GetFullPath(path); probe != null; probe = Path.GetDirectoryName(probe))
        {
            if ((File.Exists(probe) || Directory.Exists(probe)) && File.GetAttributes(probe).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("请使用实际路径，跳过链接或目录联接：" + probe);
        }
    }
    public static string Size(long bytes) => bytes < 1048576 ? $"{bytes / 1024d:N1} KiB" :
        bytes < 1073741824 ? $"{bytes / 1048576d:N1} MiB" : $"{bytes / 1073741824d:N2} GiB";
    public static long Bytes(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
}

static partial class Models
{
    [GeneratedRegex(@"^(.+?)-(\d{5})-of-(\d{5})(\.gguf|\.safetensors)$", RegexOptions.IgnoreCase)]
    internal static partial Regex Shard();
    public static string[] MissingShards(IEnumerable<string> paths)
    {
        string[] all = paths.ToArray();
        return all.SelectMany(path =>
        {
            var hit = Shard().Match(Path.GetFileName(path));
            if (!hit.Success) return Array.Empty<string>();
            int total = int.Parse(hit.Groups[3].Value);
            if (total is < 1 or > 1024 || int.Parse(hit.Groups[2].Value) < 1 || int.Parse(hit.Groups[2].Value) > total)
                throw new IOException("无效的分片编号：" + path);
            return Enumerable.Range(1, total).Select(n => Path.Combine(Path.GetDirectoryName(path)!,
                $"{hit.Groups[1].Value}-{n:D5}-of-{total:D5}{hit.Groups[4].Value}"));
        }).Distinct(StringComparer.OrdinalIgnoreCase).Except(all, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static List<string> Discover(string input)
    {
        string path = Path.GetFullPath(input.Trim().Trim('"'));
        Data.CheckPlain(path);
        if (Directory.Exists(path))
            return Directory.GetFiles(path, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
            }).Where(p => !IsPartial(p)).Order().ToList();
        if (!File.Exists(path)) throw new IOException("找不到路径：" + path);
        if (IsPartial(path)) throw new IOException("下载尚未完成：" + path);
        string name = Path.GetFileName(path);
        var shard = Shard().Match(name);
        string[] siblings = Directory.GetFiles(Path.GetDirectoryName(path)!);
        return new[] { path }.Concat(siblings.Where(p => !Data.Same(p, path) && !IsPartial(p) &&
            (shard.Success && SameSeries(shard, Shard().Match(Path.GetFileName(p))) ||
             Path.GetFileName(p).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(p).StartsWith("mtp-", StringComparison.OrdinalIgnoreCase)))).ToList();
    }
    static bool SameSeries(Match a, Match b) => b.Success && Data.Same(a.Groups[1].Value, b.Groups[1].Value)
        && a.Groups[3].Value == b.Groups[3].Value && Data.Same(a.Groups[4].Value, b.Groups[4].Value);
    public static bool IsPartial(string p) => Regex.IsMatch(p, @"\.(part|partial|crdownload|download|tmp|aria2|td)(\.|$)", RegexOptions.IgnoreCase);
    public static string ModelName(string file)
    {
        var shard = Shard().Match(Path.GetFileName(file));
        return shard.Success ? shard.Groups[1].Value : Path.GetFileNameWithoutExtension(file);
    }
    public static Model? MatchProfile(IEnumerable<Model> profiles, string[] sources, string[] targets)
    {
        foreach (var profile in profiles.Where(m => m.Configured && !m.Ollama && m.DeletePending.Count == 0 &&
            (m.Verified || m.Id.StartsWith("local-"))))
        {
            var inputs = profile.Files.Where(f => !f.PackInput && f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (inputs.Length == 0 || inputs.Any(f => !sources.Any(s => Data.Same(Path.GetFileName(s), Path.GetFileName(f.Path))))) continue;
            var model = Data.Clone(profile);
            model.Id = Guid.NewGuid().ToString("N");
            model.Run = null;
            model.Error = "";
            model.Verified = false;
            model.Hidden = false;
            model.Args = model.Args.Select(a => Replace(a, inputs, sources, targets)).ToArray();
            model.Files = model.Files.Where(f => !inputs.Contains(f) && !Data.Same(f.Path, profile.Config))
                .Select(f => f with { Managed = false }).ToList();
            model.Files.AddRange(targets.Select(t => new Asset(t, true)));
            return model;
        }
        return null;
    }
    public static string Replace(string input, Asset[] assets, string[] sources, string[] targets)
    {
        foreach (var asset in assets)
        {
            int index = Array.FindIndex(sources, p => Data.Same(Path.GetFileName(p), Path.GetFileName(asset.Path)));
            if (index >= 0) input = input.Replace(asset.Path, targets[index], StringComparison.OrdinalIgnoreCase);
        }
        return input;
    }
    public static void Copy(Model model, string[] sources, string destination, bool reuse, CancellationToken cancel,
        IProgress<string>? progress, string[]? final = null)
    {
        var missing = MissingShards(sources);
        if (missing.Length > 0) throw new IOException("缺少分片：\n" + string.Join("\n", missing));
        Data.CheckPlain(destination);
        foreach (var source in sources) Data.CheckPlain(source);
        string stage = destination + ".import-" + model.Id;
        final ??= sources.Select(s => Path.Combine(destination, Path.GetFileName(s))).ToArray();
        if (final.Length != sources.Length || final.Any(p => !Data.Under(p, destination)) ||
            final.Distinct(StringComparer.OrdinalIgnoreCase).Count() != final.Length)
            throw new IOException("导入文件映射与目标文件夹不一致。");
        if (sources.Any(s => Data.Under(s, destination))) throw new IOException("源文件已经在目标文件夹中，请使用「接入已有部署」。");
        if (!reuse && new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace < sources.Sum(Data.Bytes))
            throw new IOException("目标磁盘空间不足，源文件已保留。");
        var records = new List<SourceCopy>();
        bool promoted = false;
        if (!reuse) Directory.CreateDirectory(stage);
        try
        {
            for (int i = 0; i < sources.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string source = sources[i];
                string copy = reuse ? final[i] : Path.Combine(stage, Path.GetRelativePath(destination, final[i]));
                Data.CheckPlain(copy);
                progress?.Report($"正在{(reuse ? "核对" : "复制")} {i + 1}/{sources.Length} · {Path.GetFileName(source)}");
                using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!reuse)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var buffer = new byte[4 * 1024 * 1024];
                    int count;
                    while ((count = input.Read(buffer)) > 0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, count);
                    }
                    output.Flush(true);
                    input.Position = 0;
                }
                using var check = File.OpenRead(copy);
                progress?.Report("正在校验 SHA-256 · " + Path.GetFileName(source));
                string hash = Hash(input, cancel);
                if (hash != Hash(check, cancel)) throw new IOException("目标内容不同：" + copy);
                records.Add(new(source, final[i], hash));
            }
            cancel.ThrowIfCancellationRequested();
            if (!reuse)
            {
                Directory.Move(stage, destination);
                promoted = true;
            }
            model.Cleanup = records;
        }
        finally
        {
            if (!reuse && !promoted)
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
    static string Hash(Stream stream, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[4 * 1024 * 1024];
        int count;
        while ((count = stream.Read(buffer)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    public static string? CleanSource(SourceCopy item, CancellationToken cancel)
    {
        try
        {
            if (!File.Exists(item.Source)) return null;
            Data.CheckPlain(item.Source);
            Data.CheckPlain(item.Target);
            using var target = File.OpenRead(item.Target);
            using var source = File.Open(item.Source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (Hash(source, cancel) != item.Hash || Hash(target, cancel) != item.Hash)
                return "文件内容已改变，已保留源文件：" + item.Source;
            File.Delete(item.Source);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }
}

