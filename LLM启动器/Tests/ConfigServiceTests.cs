using System;
using System.IO;
using LLM启动器.Core;
using Tests;

public static class ConfigServiceTests
{
    public static void Register()
    {
        TestRunner.Case("Config: 缺 config.json → 空配置 + Warnings，不抛", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var svc = new ConfigService(dir);
                Check.Equal(0, svc.Current.Engines.Count, "引擎数应为 0");
                Check.True(svc.Warnings.Count > 0, "应有警告");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Config: 相对路径按 AppRoot 展开", () =>
        {
            var dir = MakeTempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "config.json"),
                    "{\"引擎目录\": \"引擎\", \"模型目录\": \"模型\\\\models\", \"模板目录\": \"\"}");
                var svc = new ConfigService(dir);
                Check.True(Path.IsPathRooted(svc.Current.EngineDir), "引擎目录应为绝对路径");
                Check.Equal(Path.GetFullPath(Path.Combine(dir, "引擎")), svc.Current.EngineDir, "引擎目录展开");
                Check.Equal(Path.GetFullPath(Path.Combine(dir, "模型", "models")), svc.Current.ModelDir, "模型目录展开");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Config: 模型格式 Normalize（带点/大写 → 小写无点）", () =>
        {
            Check.Equal("gguf", ConfigService.Normalize(".GGUF"), ".GGUF → gguf");
            Check.Equal("ninfer", ConfigService.Normalize("NInfer"), "NInfer → ninfer");
            Check.Equal("", ConfigService.Normalize(""), "空串保持空");
        });
        TestRunner.Case("Config: Reload() 重读 config.json 并清空旧警告", () =>
        {
            var dir = MakeTempDir();
            try
            {
                var svc = new ConfigService(dir);   // 无文件 → 警告
                Check.True(svc.Warnings.Count > 0, "缺配置应有警告");

                File.WriteAllText(Path.Combine(dir, "config.json"),
                    "{\"引擎目录\": \"引擎\", \"模型目录\": \"模型\"}");
                svc.Reload();
                Check.Equal(0, svc.Warnings.Count, "重载成功后旧警告应清空");
                Check.Equal(Path.GetFullPath(Path.Combine(dir, "引擎")), svc.Current.EngineDir, "新配置生效");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Config: {\"引擎\":null} 不崩，引擎列表为空 + 有警告", () =>
        {
            var dir = MakeTempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "config.json"), "{\"引擎\": null}");
                var svc = new ConfigService(dir);
                Check.True(svc.Current.Engines != null, "Engines 不应为 null");
                Check.Equal(0, svc.Current.Engines.Count, "引擎数应为 0");

                var list = new EngineService().GetEngines(svc.Current);
                Check.Equal(0, list.Count, "GetEngines 应返回空");
            }
            finally { DeleteDir(dir); }
        });

        TestRunner.Case("Config: {\"默认参数\":null} 不崩，DefaultArgs 非 null", () =>
        {
            var dir = MakeTempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "config.json"),
                    "{\"引擎\":{\"llama\":{\"默认参数\":null,\"模型格式\":\"gguf\",\"exe名\":\"llama-server.exe\",\"exe路径\":\"C:\\\\x\\\\llama-server.exe\"}}}");
                var svc = new ConfigService(dir);
                var ec = svc.Current.Engines["llama"];
                Check.True(ec != null, "引擎节点不应为 null");
                Check.True(ec.DefaultArgs != null, "DefaultArgs 不应为 null（null 合并）");
                Check.Equal(0, ec.DefaultArgs.Count, "DefaultArgs 应为空列表");
            }
            finally { DeleteDir(dir); }
        });
    }

    private static string MakeTempDir() =>
        Directory.CreateTempSubdirectory("llm_launcher_test_").FullName;

    private static void DeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
    }
}
