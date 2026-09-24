using Tests;

public static class Program
{
    public static int Main()
    {
        ConfigServiceTests.Register();
        EngineServiceTests.Register();
        ModelServiceTests.Register();
        return TestRunner.RunAll();
    }
}
