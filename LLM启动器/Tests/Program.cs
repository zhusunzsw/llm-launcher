using Tests;

public static class Program
{
    public static int Main()
    {
        ConfigServiceTests.Register();
        EngineServiceTests.Register();
        ModelServiceTests.Register();
        ParamServiceTests.Register();
        LauncherServiceTests.Register();
        return TestRunner.RunAll();
    }
}
