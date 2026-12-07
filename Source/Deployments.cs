using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModelManager;

static class Deployments
{
    static readonly string[] GroupedLlamaFlags =
        ["--spec-type", "--spec-draft-n-max", "--cache-type-k", "--cache-type-v", "-cmoe", "--cpu-moe",
         "--n-cpu-moe", "--moe-cache-mib", "--moe-cache-cpu-share"];

    public static bool NormalizeLegacyLlamaArgs(Model model)
    {
        if (model.Backend != "llama-server") return false;
        var normalized = new List<string>();
        bool changed = false;
        foreach (string argument in model.Args)
        {
            string trimmed = argument.Trim();
            if (!GroupedLlamaFlags.Any(flag => trimmed.StartsWith(flag + " ", StringComparison.OrdinalIgnoreCase)))
            {
                normalized.Add(argument);
                continue;
            }

            string[] groups = Regex.Split(trimmed, @"\s+(?=(?:--[A-Za-z]|-[A-Za-z]))");
            if (groups.Length < 2)
            {
                normalized.Add(argument);
                continue;
            }
            foreach (string group in groups)
            {
                int separator = group.IndexOfAny([' ', '\t']);
                if (separator < 0) normalized.Add(group);
                else
                {
                    normalized.Add(group[..separator]);
                    string value = group[(separator + 1)..].Trim();
                    if (value.Length > 0) normalized.Add(value);
                }
            }
            changed = true;
        }

        if (changed) model.Args = normalized.ToArray();

        bool hasMmprojFlag = model.Args.Any(argument => argument.Equals("--mmproj", StringComparison.OrdinalIgnoreCase));
        if (!hasMmprojFlag)
        {
            int projection = Array.FindIndex(model.Args, argument =>
                Path.GetFileName(argument).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(argument).Equals(".gguf", StringComparison.OrdinalIgnoreCase));
            if (projection >= 0)
            {
                model.Args = [.. model.Args[..projection], "--mmproj", .. model.Args[projection..]];
                changed = true;
            }
        }
        return changed;
    }

    static string[] ContextFlags(string backend) =>
        backend == "llama-server" ? ["--ctx-size", "-c"] : ["--max-context"];
    public static bool SupportsContext(string backend) => backend is "Strata" or "PolyStrata" or "llama-server";
    public static int? ReadContext(Model model)
    {
        if (model.ContextTokens is int saved) return saved;
        if (!SupportsContext(model.Backend)) return null;
        var args = model.Args;
        if (model.Strata)
        {
            if (!File.Exists(model.Config)) return null;
            try
            {
                args = JsonNode.Parse(File.ReadAllText(model.Config))?["args"] is JsonArray values
                    ? values.Select(value => value?.ToString() ?? "").ToArray() : [];
            }
            catch (System.Text.Json.JsonException) { return null; }
        }
        int? context = null;
        for (int i = 0; i < args.Length; i++)
        {
            var pieces = args[i].Split('=', 2);
            if (!ContextFlags(model.Backend).Contains(pieces[0])) continue;
            string value = pieces.Length == 2 ? pieces[1] : i + 1 < args.Length ? args[++i] : "";
            if (int.TryParse(value, out int tokens) && tokens > 0) context = tokens;
        }
        return context;
    }
    public static string[] ApplyContext(string[] args, string backend, int tokens)
    {
        var flags = ContextFlags(backend);
        var result = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            var pieces = args[i].Split('=', 2);
            if (!flags.Contains(pieces[0])) { result.Add(args[i]); continue; }
            if (pieces.Length == 1 && i + 1 < args.Length && int.TryParse(args[i + 1], out _)) i++;
        }
        result.AddRange([flags[0], tokens.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return result.ToArray();
    }
    public static void ApplyStrataContext(JsonObject config, string backend, int tokens)
    {
        foreach (string key in new[] { "args", "args_written" })
        {
            if (key == "args_written" && config[key] is not JsonArray) continue;
            string[] args = config[key] is JsonArray values ? values.Select(value => value?.ToString() ?? "").ToArray() : [];
            config[key] = new JsonArray(ApplyContext(args, backend, tokens).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        }
    }
    public static string[] Backends = ["自定义", "llama-server", "Strata", "PolyStrata", "Ollama 共享", "Ollama 独立"];
    static readonly string DesktopLaunchers = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "本地AI快捷方式");
    public static (string Name, string Path)[] Tools =
    [
        ("SillyTavern", Path.Combine(DesktopLaunchers, "启动 酒馆（SillyTavern）.lnk")),
        ("Luker", Path.Combine(DesktopLaunchers, "启动 Luker.lnk")),
        ("Qwen-Image-2.1-Turbo（ImageAITurboU）", Path.Combine(DesktopLaunchers, "启动 Qwen-Image-2.1-Turbo（ImageAITurboU）.lnk")),
        ("像素酒馆", @"F:\像素酒馆\pixel-tavern-desktop.exe"),
        ("DeepSeek Harness", @"F:\DeepSeek Harness\DeepSeek Harness.exe")
    ];
    public static Model[] Local()
    {
        var models = new List<Model>();
        var qwenFile = @"F:\Strata-data\models\Qwen3.6-35B-A3B-UD-IQ4_XS\Qwen3.6-35B-A3B-UD-IQ4_XS.gguf";
        var qwenProj = Path.Combine(Path.GetDirectoryName(qwenFile)!, "mmproj-F16.gguf");
        if (File.Exists(@"F:\Qwen-Local\llama-server.exe"))
            models.Add(new()
            {
                Id = "local-qwen36", Name = "Qwen3.6 35B", Backend = "llama-server", Port = 8084,
                Identity = "qwen3.6-35b-a3b", Exe = @"F:\Qwen-Local\llama-server.exe", Cwd = @"F:\Qwen-Local",
                Files = [new(qwenFile), new(qwenProj)],
                Args = ["--model", qwenFile, "--mmproj", qwenProj, "--no-mmproj-offload", "--ctx-size", "262144",
                    "--flash-attn", "on", "--cache-type-k", "q8_0", "--cache-type-v", "q8_0", "--parallel", "1",
                    "--host", "127.0.0.1", "--port", "{port}", "--alias", "qwen3.6-35b-a3b"]
            });
        void Add(string id, string name, string backend, string folder, string config, int port)
        {
            if (!File.Exists(config)) return;
            var model = new Model { Id = id, Name = name, Backend = backend, Cwd = folder, Port = port, Config = config,
                Exe = Path.Combine(folder, @".venv\Scripts\python.exe") };
            ReadStrata(model);
            models.Add(model);
        }
        Add("local-deepseek", "DeepSeek V4.1 Flash", "Strata", @"F:\Strata-DeepSeek",
            @"F:\Strata-DeepSeek\strata-deepseek-v4.1-flash-ist-das-2.00bpw.json", 8082);
        Add("local-gemma", "Gemma 4", "PolyStrata", @"F:\PolyStrata-Gemma",
            @"F:\PolyStrata-Gemma\strata-gemma4-gemma-4-26b-a4b-it-ud-q4_k_m.json", 8083);
        if (Directory.Exists(@"F:\Strata-Models"))
        {
            var files = Directory.GetFiles(@"F:\Strata-Models", "*.gguf").Select(p => new Asset(p)).ToList();
            if (Directory.Exists(@"F:\Strata-data\packs\iq3_xxs")) files.Add(new(@"F:\Strata-data\packs\iq3_xxs"));
            if (files.Count > 0)
            {
                const string root = @"F:\Strata-DeepSeek";
                const string pack = @"F:\Strata-data\packs\iq3_xxs";
                var qwen = new Model { Id = "local-qwen38", Name = "Qwen3.8 IQ3_XXS", Backend = "Strata", Port = 8081,
                    Files = files, Identity = "qwen3.8-flash-next-iq3_xxs", Cwd = root };
                string engine = Path.Combine(root, @"engine\strata.exe");
                string python = Path.Combine(root, @".venv\Scripts\python.exe");
                string vision = Path.Combine(root, @"engine\strata-vision.exe");
                string proj = @"F:\Strata-Models\mmproj-Qwen3.8-Flash-Next-BF16.gguf";
                string weights = @"F:\Strata-Models\Qwen3.8-Flash-Next-GSQ-RCO-abliterated-IQ3_XXS-00001-of-00002.gguf";
                string ple = weights.Replace("-00001-of-", "-00002-of-");
                if (File.Exists(engine) && File.Exists(python) && File.Exists(Path.Combine(pack, "experts.bin"))
                    && File.Exists(weights) && File.Exists(ple))
                {
                    qwen.Exe = python;
                    qwen.Config = Path.Combine(Data.Home, "profiles", "local-qwen38.json");
                    if (!File.Exists(qwen.Config))
                    {
                        var args = new JsonArray("--pack", pack, "--native", weights, "--ple-gguf", ple,
                            "--mmap-experts", "--expert-cache", "auto", "--prefill", "512",
                            "--max-context", "65536", "--kv", "int8");
                        string expertProfile = Path.Combine(root, @"data\expert-profile.bin");
                        if (File.Exists(expertProfile)) { args.Add("--expert-profile"); args.Add(expertProfile); }
                        const string mtp = @"F:\Strata-data\mtp\rt";
                        if (File.Exists(Path.Combine(mtp, "dense.bin")))
                            foreach (var arg in new[] { "--mtp", mtp, "--spec", "4", "--spec-min-p", "0.5" }) args.Add(arg);
                        var config = new JsonObject
                        {
                            ["exe"] = engine, ["cwd"] = root, ["model_name"] = qwen.Identity,
                            ["tokenizer"] = Path.Combine(pack, "tokenizer"),
                            ["args"] = args,
                            ["lib_dirs"] = new JsonArray(Path.GetDirectoryName(engine)),
                            ["gpu"] = 0,
                            ["engine_ready_s"] = 900
                        };
                        if (File.Exists(vision) && File.Exists(proj) && File.Exists(weights))
                            config["vision"] = new JsonObject { ["exe"] = vision, ["mmproj"] = proj, ["model"] = weights,
                                ["gpu"] = false, ["threads"] = 8 };
                        Data.Write(qwen.Config, config);
                    }
                    ReadStrata(qwen);
                    qwen.Files = qwen.Files.Concat(files).DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
                }
                models.Add(qwen);
            }
        }
        return models.ToArray();
    }
    public static Model? GenericLlama(string[] sources, string[] targets)
    {
        const string exe = @"F:\Qwen-Local\llama-server.exe";
        if (!File.Exists(exe)) return null;
        var extras = targets.Where(t => Path.GetFileName(t).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (extras.Length > 1) return null;
        var weights = targets.Where(t => t.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !extras.Contains(t)
            && !Path.GetFileName(t).StartsWith("mtp-", StringComparison.OrdinalIgnoreCase) && !DsparkFile(t)).Order().ToArray();
        if (weights.Length == 0 || weights.Select(Models.ModelName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            return null;
        using var header = File.OpenRead(sources[Array.IndexOf(targets, weights[0])]);
        Span<byte> magic = stackalloc byte[4];
        if (header.Read(magic) != 4 || !magic.SequenceEqual("GGUF"u8)) return null;
        string identity = Models.ModelName(weights[0]);
        var args = new List<string> { "--model", weights[0], "--alias", identity,
            "--host", "127.0.0.1", "--port", "{port}", "--ctx-size", "4096" };
        if (extras.Length == 1) args.AddRange(["--mmproj", extras[0], "--no-mmproj-offload"]);
        var drafts = targets.Where(DsparkFile).ToArray();
        if (drafts.Length > 1) return null;
        if (drafts.Length == 1)
        {
            DsparkMetadata.ValidatePair(sources[Array.IndexOf(targets, weights[0])], sources[Array.IndexOf(targets, drafts[0])]);
            args.AddRange(DsparkArgs(drafts[0]));
        }
        return new Model { Name = identity, Identity = identity, Exe = exe, Cwd = Path.GetDirectoryName(exe)!,
            Backend = "llama-server", Files = targets.Select(t => new Asset(t, true)).ToList(), Args = args.ToArray() };
    }
    internal static bool DsparkFile(string path) => Path.GetFileName(path).StartsWith("dspark-", StringComparison.OrdinalIgnoreCase)
        && Data.Same(Path.GetExtension(path), ".gguf");
    internal static string[] DsparkArgs(string path) => ["--spec-type", "draft-dspark", "--spec-draft-model", path];
    public static bool ConfigureImportedGguf(Model model)
    {
        if (model.Configured || model.Backend != "自定义" || !model.AutoConfigureGguf || model.Hidden ||
            model.DeletePending.Count != 0 || model.Args.Length != 0 || model.Config.Length != 0 ||
            model.Files.Count == 0 || model.Files.Any(file => !file.Managed))
            return false;
        var paths = model.Files.Select(file => file.Path).ToArray();
        if (paths.Any(path => !File.Exists(path)) || Models.MissingShards(paths).Length != 0) return false;
        var preset = GenericLlama(paths, paths);
        if (preset == null) return false;
        model.Backend = preset.Backend;
        model.Exe = preset.Exe;
        model.Cwd = preset.Cwd;
        model.Args = preset.Args;
        model.Identity = preset.Identity;
        return true;
    }
    public static void ReadStrata(Model model)
    {
        var cfg = JsonNode.Parse(File.ReadAllText(model.Config))!.AsObject();
        model.Identity = cfg["model_name"]?.ToString() ?? "";
        model.Args = [@"serve\server.py", "--engine", "strata", "--host", "127.0.0.1", "--port", "{port}"];
        var args = cfg["args"]?.AsArray().Select(v => v?.ToString() ?? "").ToArray() ?? [];
        var paths = new List<string>();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] is "--model" or "--pack" or "--draft-model" or "--mmproj" or "--expert-profile"
                or "--native" or "--ple-gguf" or "--mtp")
                paths.Add(Path.GetFullPath(args[i + 1], model.Cwd));
        foreach (string key in new[] { "mmproj", "model" })
            if (cfg["vision"] is JsonObject vision && vision[key]?.ToString() is string path)
                paths.Add(Path.GetFullPath(path, model.Cwd));
        model.Files = paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new Asset(path)).ToList();
        foreach (string pack in paths.Where(p => File.Exists(Path.Combine(p, "tensors.txt"))))
        {
            string? data = Directory.GetParent(pack)?.Parent?.FullName;
            if (data == null) continue;
            string expectedRoot = Path.Combine(data, "models", Path.GetFileName(pack));
            foreach (string line in File.ReadLines(Path.Combine(pack, "tensors.txt")).TakeWhile(l => l.StartsWith("file ")))
            {
                string[] fields = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 3) continue;
                string expected = Path.GetFullPath(fields[2], expectedRoot);
                string besidePack = Path.GetFullPath(fields[2], pack);
                model.Files.Add(new(File.Exists(besidePack) ? besidePack : expected, PackInput: true));
            }
        }
    }
    public static void Validate(Model m)
    {
        if (!m.Configured) throw new IOException("请先编辑运行配置。");
        if (m.Backend == "自定义" && (!m.HealthPath.StartsWith('/') || m.HealthPath.StartsWith("//")))
            throw new IOException("自定义就绪路径须以 / 开头。");
        if (m.Identity.Trim().Length == 0 && (m.Backend != "自定义" || m.HealthPath == "/v1/models"))
            throw new IOException("请填写接口返回的模型名称。");
        if (m.Shared) return;
        if (m.Ollama && (!m.Environment.TryGetValue("OLLAMA_MODELS", out string? store)
            || !Directory.Exists(store)))
            throw new IOException("请在环境变量中指定已有的 OLLAMA_MODELS 模型目录。");
        if (!File.Exists(m.Exe)) throw new IOException("找不到启动程序：" + m.Exe);
        if (!Directory.Exists(m.Cwd)) throw new IOException("找不到工作目录：" + m.Cwd);
        if (!m.Ollama && !m.Args.Concat(m.Environment.Values).Any(a => a.Contains("{port}", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("请在启动参数或环境变量中使用 {port}。脚本须使用传入的端口并等待后端退出。");
        if (m.Strata && !File.Exists(m.Config)) throw new IOException("找不到 Strata 配置文件：" + m.Config);
        var paths = m.Files.Select(f => f.Path).ToArray();
        var missing = paths.Where(p => !File.Exists(p) && !Directory.Exists(p))
            .Concat(Models.MissingShards(m.Files.Where(f => !f.PackInput).Select(f => f.Path))).Distinct();
        if (missing.Any()) throw new IOException("缺少运行文件：\n" + string.Join("\n", missing));
        if (m.Strata)
        {
            var cfg = JsonNode.Parse(File.ReadAllText(m.Config))!.AsObject();
            if (cfg["exe"]?.ToString() is not string engine || !File.Exists(Path.GetFullPath(engine, m.Cwd)))
                throw new IOException("找不到 Strata 引擎：" + cfg["exe"]);
            if (cfg["tokenizer"]?.ToString() is string tokenizer && !Directory.Exists(Path.GetFullPath(tokenizer, m.Cwd))
                && !File.Exists(Path.GetFullPath(tokenizer, m.Cwd))) throw new IOException("找不到 tokenizer：" + tokenizer);
        }
    }
    public static void RemapStrata(Model model, Model profile, string[] sources, string[] targets)
    {
        if (!model.Strata) return;
        var inputs = profile.Files.Where(a => !a.PackInput && a.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).ToArray();
        var cfg = JsonNode.Parse(File.ReadAllText(profile.Config))!.AsObject();
        foreach (var key in new[] { "args", "args_written" })
            if (cfg[key] is JsonArray args)
                for (int i = 0; i < args.Count; i++)
                    if (args[i]?.ToString() is string value) args[i] = Models.Replace(value, inputs, sources, targets);
        if (cfg["vision"] is JsonObject vision)
            foreach (var key in new[] { "mmproj", "model" })
                if (vision[key]?.ToString() is string value) vision[key] = Models.Replace(value, inputs, sources, targets);
        model.Config = Path.Combine(Data.Home, "profiles", model.Id + ".json");
        Data.Write(model.Config, cfg);
        model.Files.Add(new(model.Config, true));
    }
    public static void UseVisionProjector(Model model, string projector)
    {
        if (model.Backend == "llama-server")
        {
            var args = new List<string>();
            for (int i = 0; i < model.Args.Length; i++)
            {
                string arg = model.Args[i];
                if (arg == "--mmproj") { if (i + 1 < model.Args.Length) i++; continue; }
                if (arg.StartsWith("--mmproj=", StringComparison.OrdinalIgnoreCase)) continue;
                args.Add(arg);
            }
            args.AddRange(["--mmproj", projector]);
            if (!args.Contains("--no-mmproj-offload", StringComparer.OrdinalIgnoreCase)) args.Add("--no-mmproj-offload");
            model.Args = args.ToArray();
            return;
        }
        if (model.Strata)
        {
            if (!File.Exists(model.Config)) throw new IOException("找不到视觉配置文件：" + model.Config);
            var config = JsonNode.Parse(File.ReadAllText(model.Config))?.AsObject()
                ?? throw new IOException("视觉配置文件格式无效：" + model.Config);
            if (config["vision"] is not JsonObject vision || string.IsNullOrWhiteSpace(vision["exe"]?.ToString()))
                throw new IOException("该 Strata 配置没有可复用的图片视觉后端，请先选用支持图片的模型配置。");
            vision["mmproj"] = projector;
            Data.Write(model.Config, config);
            return;
        }
        throw new IOException("当前后端不支持共用图片视觉投影；请选择 llama-server 或带视觉配置的 Strata 部署。");
    }
}
