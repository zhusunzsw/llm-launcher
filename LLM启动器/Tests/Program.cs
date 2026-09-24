using Tests;

public static class Program
{
    public static int Main()
    {
        ConfigServiceTests.Register();
        EngineServiceTests.Register();
        return TestRunner.RunAll();
    }
}
