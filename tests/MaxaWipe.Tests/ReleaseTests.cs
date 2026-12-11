using MaxaWipe.Core.Programs;

namespace MaxaWipe.Tests;

/// <summary>Стъпка 10: самият MaxaWipe не се деинсталира отвътре; инсталаторът е както трябва.</summary>
public class ReleaseTests
{
    private static InstalledProgram P(string name, string loc = "") => new() { Id = "x", Name = name, InstallLocation = loc };

    [Theory]
    [InlineData("MaxaWipe", true)]
    [InlineData("maxawipe 1.0.0", true)]
    [InlineData("MaxaWiper Pro", false)]
    [InlineData("MaxaVault", false)]
    public void Self_is_recognized_by_name(string name, bool self) =>
        Assert.Equal(self, InstalledPrograms.IsMaxaWipe(P(name)));

    [Fact]
    public void Self_is_recognized_by_folder()
    {
        Assert.True(InstalledPrograms.IsMaxaWipe(P("Нещо друго", @"C:\Program Files\MW\"), @"c:\program files\mw"));
        Assert.False(InstalledPrograms.IsMaxaWipe(P("Нещо друго", @"C:\Program Files\Other"), @"C:\Program Files\MW"));
        Assert.False(InstalledPrograms.IsMaxaWipe(P("Нещо друго"), @"C:\Program Files\MW"));
    }

    [Fact]
    public void Installer_english_first_language_file_and_no_leftovers()
    {
        var iss = File.ReadAllText(Path.Combine(SkeletonTests.FindRepoRoot(), "installer", "MaxaWipe.iss"));
        var en = iss.IndexOf("Name: \"en\"", StringComparison.Ordinal);
        var bg = iss.IndexOf("Name: \"bg\"", StringComparison.Ordinal);
        Assert.True(en > 0 && bg > en, "English трябва да е пръв");
        Assert.Contains("LanguageDetectionMethod=none", iss);
        Assert.Contains("{app}\\language.txt", iss);
        Assert.Contains("{userappdata}\\MaxaWipe", iss);           // деинсталаторът маха и настройките
        Assert.Contains("AppMutex=Local\\MaxaWipe.App", iss);     // същото име като в App.xaml.cs
        var app = File.ReadAllText(Path.Combine(SkeletonTests.FindRepoRoot(), "src", "MaxaWipe.App", "App.xaml.cs"));
        Assert.Contains(@"@""Local\MaxaWipe.App""", app);
    }
}
