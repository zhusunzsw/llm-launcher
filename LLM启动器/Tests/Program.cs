using Tests;

public static class Program
{
    public static int Main()
    {
        ConfigServiceTests.Register();
        return TestRunner.RunAll();
    }
}
