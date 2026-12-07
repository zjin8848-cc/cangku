namespace ModelManager;

sealed partial class MainWindow
{
    void AddLlamaUpdater(FlowLayoutPanel toolList)
    {
        var directories = catalog.Models.Where(model => model.Backend == "llama-server" && !string.IsNullOrWhiteSpace(model.Exe))
            .Select(model => Path.GetDirectoryName(Path.GetFullPath(model.Exe))!)
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var row = Ui.Flow();
        row.Controls.Add(Ui.Label("llama.cpp 后端目录"));
        var folder = new ComboBox { Width = 500, DropDownStyle = ComboBoxStyle.DropDownList };
        folder.Items.AddRange(directories);
        if (directories.Length > 0) folder.SelectedIndex = 0;
        row.Controls.Add(folder);
        row.Controls.Add(Ui.Label("更新通道"));
        var channel = new ComboBox { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList };
        channel.Items.AddRange(["最新稳定版", "最新发布版（含新功能）"]);
        channel.SelectedIndex = 0;
        row.Controls.Add(channel);
        var update = Ui.Button("更新后端", () => Act(async () =>
        {
            if (folder.SelectedItem is not string selected || !Directory.Exists(selected))
                throw new IOException("当前没有可更新的 llama-server 后端目录。");
            bool rolling = channel.SelectedIndex == 1;
            string channelName = rolling ? "最新发布版" : "最新稳定版";
            if (MessageBox.Show(this,
                $"从 llama.cpp 官方发布页下载{channelName} Windows x64 构建并更新此目录吗？\r\n\r\n{selected}\r\n\r\n更新会先备份旧后端；该目录中运行的模型必须先停止。",
                "更新 llama.cpp 后端", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
            var progress = new Progress<string>(message => notice.Text = message);
            notice.Text = await LlamaUpdater.UpdateAsync(selected, rolling, progress);
        }));
        update.Enabled = directories.Length > 0;
        row.Controls.Add(update);
        toolList.Controls.Add(row);
        toolList.Controls.Add(Ui.Label(directories.Length == 0
            ? "没有发现已配置的 llama-server 后端。"
            : "稳定版适合日常使用；最新发布版可包含更新参数（如 MTP、MoE CPU 卸载），也可能有新问题。自动匹配 CUDA / Vulkan / CPU，并在更新前备份。"));
    }
}
