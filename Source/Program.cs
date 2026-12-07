namespace ModelManager;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--worker", var file])
        {
            Runtime.Worker(file).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--verify", var mode])
        {
            Verification.Run(mode).GetAwaiter().GetResult();
            return;
        }
        using var mutex = new Mutex(true, "Local\\ModelManager-UI", out bool first);
        if (!first)
        {
            MessageBox.Show("模型管理器窗口已打开。", "本地模型管理器");
            return;
        }
        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(args is ["--attach-dspark", var modelId, var draft]
                ? new MainWindow(modelId, draft) : new MainWindow());
        }
        catch (Exception e) { MessageBox.Show(e.Message, "模型管理器"); }
    }
}
