using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace ModelManager;

static class LlamaUpdater
{
    static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = true })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public static async Task<string> UpdateAsync(string folder, bool rolling = false, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        folder = Path.GetFullPath(folder);
        string installedExe = Path.Combine(folder, "llama-server.exe");
        if (!File.Exists(installedExe)) throw new IOException("所选目录中找不到 llama-server.exe：" + folder);
        Data.CheckPlain(folder);
        EnsureStopped(folder);

        progress?.Report("正在读取当前后端版本…");
        string installedVersion = await Version(installedExe, cancellationToken);
        int installedBuild = BuildNumber(installedVersion);

        string tag;
        int latestBuild;
        if (rolling)
        {
            progress?.Report("正在查询 llama.cpp 官方最新发布构建…");
            string releaseHtml = await Client.GetStringAsync("https://github.com/ggml-org/llama.cpp/releases", cancellationToken);
            var rollingTag = Regex.Match(releaseHtml, @"/ggml-org/llama\.cpp/releases/(?:tag|download)/(?<tag>b\d+)", RegexOptions.IgnoreCase);
            if (!rollingTag.Success) throw new IOException("无法从官方发布页识别最新滚动构建编号。");
            tag = rollingTag.Groups["tag"].Value;
            latestBuild = int.Parse(tag[1..], System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            progress?.Report("正在查询 llama.cpp 官方最新稳定构建…");
            string releaseHtml = await Client.GetStringAsync("https://github.com/ggml-org/llama.cpp/releases", cancellationToken);
            var tagMatch = Regex.Match(releaseHtml, @"/ggml-org/llama\.cpp/releases/tag/(?<tag>b\d+)", RegexOptions.IgnoreCase);
            if (!tagMatch.Success) throw new IOException("无法从官方发布页识别最新构建编号。");
            tag = tagMatch.Groups["tag"].Value;
            latestBuild = int.Parse(tag[1..], System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!rolling && installedBuild > 0 && latestBuild < installedBuild)
            throw new IOException($"已安装构建为 b{installedBuild}，官方发布页最新构建为 {tag}；为避免降级，本次未更新。");
        if (!rolling && installedBuild > 0 && latestBuild == installedBuild)
            return $"已是最新构建 {tag}（{installedVersion.Trim()}）。";

        if (rolling && installedBuild == latestBuild)
            return $"已是最新发布构建 {tag}（{installedVersion.Trim()}）。官方发布页未提供独立的 latest 构建。";

        string assetsHtml = await Client.GetStringAsync(
            $"https://github.com/ggml-org/llama.cpp/releases/expanded_assets/{tag}", cancellationToken);
        var assetNames = Regex.Matches(assetsHtml,
                @"href=""(?<path>/ggml-org/llama\.cpp/releases/download/[^""?#]+\.zip)(?:\?[^""]*)?""",
                RegexOptions.IgnoreCase)
            .Select(match => Uri.UnescapeDataString(match.Groups["path"].Value.Split('/').Last()))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        int cudaMajor = Directory.GetFiles(folder, "*.dll")
            .Select(path => Regex.Match(Path.GetFileName(path), @"^(?:cublas|cudart|cublasLt)64_(\d+)(?:\.dll)?$", RegexOptions.IgnoreCase))
            .Where(match => match.Success)
            .Select(match => int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .DefaultIfEmpty(0).Max();

        string? backendAsset = null;
        string? runtimeAsset = null;
        string backendKind;
        if (cudaMajor > 0)
        {
            var cudaChoices = assetNames.Select(name => (Name: name,
                    Match: Regex.Match(name, $@"^llama-{Regex.Escape(tag)}-bin-win-cuda-(?<version>{cudaMajor}(?:\.\d+)*)-x64\.zip$", RegexOptions.IgnoreCase)))
                .Where(item => item.Match.Success)
                .OrderByDescending(item => ParseVersion(item.Match.Groups["version"].Value)).ToArray();
            if (cudaChoices.Length == 0)
                throw new IOException($"官方 {tag} 未提供 CUDA {cudaMajor} 的 Windows x64 后端包。");
            string cudaVersion = cudaChoices[0].Match.Groups["version"].Value;
            backendAsset = cudaChoices[0].Name;
            runtimeAsset = assetNames.FirstOrDefault(name => Data.Same(name,
                $"cudart-llama-bin-win-cuda-{cudaVersion}-x64.zip"));
            if (runtimeAsset == null) throw new IOException("官方发布页缺少配套 CUDA 运行库：" + cudaVersion);
            backendKind = $"CUDA {cudaVersion} x64";
        }
        else if (File.Exists(Path.Combine(folder, "ggml-vulkan.dll")) &&
                 assetNames.Any(name => Data.Same(name, $"llama-{tag}-bin-win-vulkan-x64.zip")))
        {
            backendAsset = $"llama-{tag}-bin-win-vulkan-x64.zip";
            backendKind = "Vulkan x64";
        }
        else
        {
            backendAsset = $"llama-{tag}-bin-win-cpu-x64.zip";
            if (!assetNames.Contains(backendAsset, StringComparer.OrdinalIgnoreCase))
                throw new IOException("官方发布页未找到兼容的 Windows x64 CPU 包。");
            backendKind = "CPU x64";
        }

        string stage = Path.Combine(Path.GetTempPath(), "ModelManager-LlamaUpdate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string bin = Path.Combine(stage, "bin");
            Directory.CreateDirectory(bin);
            string backendZip = Path.Combine(stage, backendAsset);
            await Download("https://github.com/ggml-org/llama.cpp/releases/download/" + tag + "/" + backendAsset,
                backendZip, "后端程序", progress, cancellationToken);
            ExtractRuntime(backendZip, bin, cancellationToken);
            if (runtimeAsset != null)
            {
                string runtimeZip = Path.Combine(stage, runtimeAsset);
                await Download("https://github.com/ggml-org/llama.cpp/releases/download/" + tag + "/" + runtimeAsset,
                    runtimeZip, "CUDA 运行库", progress, cancellationToken);
                ExtractRuntime(runtimeZip, bin, cancellationToken);
            }

            var updateFiles = Directory.GetFiles(bin).Where(path =>
                Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                Data.Same(Path.GetFileName(path), "LICENSE-LLVM-OpenMP")).ToArray();
            if (!updateFiles.Any(path => Data.Same(Path.GetFileName(path), "llama-server.exe")) ||
                !updateFiles.Any(path => Data.Same(Path.GetFileName(path), "llama-server-impl.dll")) ||
                cudaMajor > 0 && !updateFiles.Any(path => Data.Same(Path.GetFileName(path), "ggml-cuda.dll")))
                throw new IOException("下载的官方包缺少必要的 llama-server 文件。");

            progress?.Report("正在检查下载包能否启动…");
            string stagedVersion = await Version(Path.Combine(bin, "llama-server.exe"), cancellationToken);
            int stagedBuild = BuildNumber(stagedVersion);
            if (latestBuild > 0 && stagedBuild != latestBuild || latestBuild == 0 && stagedBuild == 0)
                throw new IOException($"下载包版本与发布页不一致：{stagedVersion.Trim()} / {tag}。");
            if (latestBuild == 0) latestBuild = stagedBuild;

            EnsureStopped(folder);
            string backup = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                $".backup-{tag}-{DateTime.Now:yyyyMMdd-HHmmss}";
            Directory.CreateDirectory(backup);
            var oldFiles = Directory.GetFiles(folder).Where(path =>
                Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                Data.Same(Path.GetFileName(path), "LICENSE-LLVM-OpenMP")).ToArray();
            foreach (string file in oldFiles) File.Copy(file, Path.Combine(backup, Path.GetFileName(file)), true);

            var oldNames = oldFiles.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            try
            {
                progress?.Report($"正在安装 {tag}（{backendKind}）…");
                foreach (string file in updateFiles)
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
                string installedAfter = await Version(installedExe, cancellationToken);
                if (BuildNumber(installedAfter) != latestBuild)
                    throw new IOException("安装后的 llama-server 版本校验未通过。");
            }
            catch
            {
                foreach (string file in updateFiles)
                {
                    string destination = Path.Combine(folder, Path.GetFileName(file));
                    if (!oldNames.Contains(Path.GetFileName(file)) && File.Exists(destination)) File.Delete(destination);
                }
                foreach (string file in oldFiles) File.Copy(Path.Combine(backup, Path.GetFileName(file)), file, true);
                throw;
            }
            return $"已更新到 {tag}（{backendKind}）。旧版备份：{backup}";
        }
        finally
        {
            try { Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static System.Version ParseVersion(string value) => System.Version.TryParse(value, out var parsed) ? parsed : new System.Version(0, 0);

    static int BuildNumber(string value)
    {
        var match = Regex.Match(value, @"\bbuild\s+(\d+)\b", RegexOptions.IgnoreCase);
        if (match.Success) return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        match = Regex.Match(value, @"\bb(\d+)\b", RegexOptions.IgnoreCase);
        if (match.Success) return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        match = Regex.Match(value, @"\bversion\s*[:=]?\s*\d+\.\d+\.\d+[-+.]?b(?<build>\d+)\b", RegexOptions.IgnoreCase);
        return match.Success ? int.Parse(match.Groups["build"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    static async Task<string> Version(string exe, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--version");
        using var process = Process.Start(start) ?? throw new IOException("无法启动 llama-server --version。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            cancellationToken.ThrowIfCancellationRequested();
            throw new IOException("llama-server --version 检查超时。");
        }
        string output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        string error = await process.StandardError.ReadToEndAsync(cancellationToken);
        string result = (output + Environment.NewLine + error).Trim();
        if (process.ExitCode != 0 || result.Length == 0) throw new IOException("无法读取 llama-server 版本：" + result);
        return result;
    }

    static void EnsureStopped(string folder)
    {
        foreach (var process in Process.GetProcessesByName("llama-server"))
        {
            using (process)
            {
                if (process.HasExited) continue;
                string? image;
                try { image = process.MainModule?.FileName; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                { throw new IOException("发现运行中的 llama-server，无法确认其文件目录。请先停止所有 llama-server 部署再更新。", e); }
                if (image == null || Data.Same(Path.GetDirectoryName(Path.GetFullPath(image))!, folder))
                    throw new IOException("llama-server 仍在运行。请先在模型库停止使用该后端目录的模型，再快速更新。");
            }
        }
    }

    static async Task Download(string url, string destination, string label, IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true);
        var buffer = new byte[1 << 20];
        long received = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            received += count;
            if (total is long length && length > 0)
                progress?.Report($"正在下载{label}… {Data.Size(received)} / {Data.Size(length)}（{received * 100 / length}%）");
            else progress?.Report($"正在下载{label}… {Data.Size(received)}");
        }
        if (total is long expected && received != expected)
            throw new IOException($"{label}下载不完整：收到 {Data.Size(received)}，预期 {Data.Size(expected)}。");
    }

    static void ExtractRuntime(string archivePath, string destination, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/') || entry.FullName.Contains('/') || entry.FullName.Contains('\\')) continue;
            string name = Path.GetFileName(entry.FullName);
            bool runtimeDll = Path.GetExtension(name).Equals(".dll", StringComparison.OrdinalIgnoreCase);
            bool backendFile = Path.GetExtension(name).Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(name).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                Data.Same(name, "LICENSE-LLVM-OpenMP");
            if (!backendFile || Data.Same(name, "LICENSE-LLVM-OpenMP") && runtimeDll) continue;
            string path = Path.Combine(destination, name);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }
}
