namespace ApexRig.App.Tests;

public sealed class DeepCleanServiceHostTests
{
    [Fact]
    public void State_path_comes_after_the_switch()
    {
        DeepCleanServiceHost.StatePathFrom(["--driver-deep-clean-service", @"D:\W\deep-clean.json"]).ShouldBe(@"D:\W\deep-clean.json");
        DeepCleanServiceHost.StatePathFrom(["--DRIVER-DEEP-CLEAN-SERVICE", @"D:\W\s.json"]).ShouldBe(@"D:\W\s.json");
        DeepCleanServiceHost.StatePathFrom(["--driver-deep-clean-service"]).ShouldBe("");   // refused: no window, exit 1
        DeepCleanServiceHost.StatePathFrom([]).ShouldBeNull();
        DeepCleanServiceHost.StatePathFrom(["--selftest"]).ShouldBeNull();
    }

    [Fact]
    public void Portable_copy_journals_in_the_work_folder()
    {
        DeepCleanServiceHost.JournalPath(@"D:\Work\621.47\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json", @"C:\ProgramData")
            .ShouldBe(@"D:\Work\621.47\" + DeepCleanServiceHost.PortableJournalName);
    }

    [Fact]
    public void Installed_exe_journals_in_program_data()
    {
        DeepCleanServiceHost.JournalPath(@"C:\Program Files\ApexRig-Control-Nowhere\ApexRig-Control.exe", @"D:\Work\621.47\deep-clean.json",
                @"C:\ProgramData")
            .ShouldBe(@"C:\ProgramData\ApexRig-Control\journal.jsonl");
    }
}
