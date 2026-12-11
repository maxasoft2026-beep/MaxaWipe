using System.Runtime.InteropServices;
using MaxaWipe.Cleanup;
using Xunit.Abstractions;

namespace MaxaWipe.Tests;

/// <summary>Запазените пароли на Windows (стъпка 7) – логиката с ПОДМЕНЕНО хранилище; истинското не се пипа.</summary>
public class CredentialTests
{
    private sealed class FakeStore(params CredentialInfo[] items) : ICredentialStore
    {
        public List<CredentialInfo> Items { get; } = [.. items];
        public List<(string, CredentialKind)> Deleted { get; } = [];
        public IReadOnlyList<CredentialInfo> List() => Items;
        public void Delete(string target, CredentialKind kind)
        {
            Deleted.Add((target, kind));
            Items.RemoveAll(c => c.Target == target && c.Kind == kind);
        }
    }

    private static CredentialInfo C(string target, CredentialKind kind = CredentialKind.Generic, string? user = "u") =>
        new(target, user, kind, 2, new DateTime(2026, 11, 1));

    [Fact]
    public void All_items_are_unchecked_and_only_in_mode_all()
    {
        var store = new FakeStore(C("git:https://github.com"), C(@"\\nas.test", CredentialKind.DomainPassword));
        var src = new CredentialsSource(store);

        Assert.Empty(src.Find(TraceContext.ForDrives(['E'])));
        Assert.Empty(src.Find(TraceContext.ForFolders([@"D:\Лични"])));

        var items = src.Find(TraceContext.ForAll()).ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.False(i.Recommended));
        Assert.All(items, i => Assert.Equal(CredentialsSource.Category, i.Category));
        Assert.All(items, i => Assert.IsType<CredentialInfo>(i.Tag));
    }

    [Fact]
    public void Only_checked_are_deleted_with_exact_target_and_kind()
    {
        // Едно и също име с два вида – трие се само избраният вид.
        var store = new FakeStore(C("TERMSRV/server", CredentialKind.DomainPassword), C("TERMSRV/server"), C("keep-me"));
        var items = new CredentialsSource(store).Find(TraceContext.ForAll()).ToList();
        var chosen = items.Where(i => i.Tag is CredentialInfo { Kind: CredentialKind.DomainPassword }).ToList();

        var r = TraceCleaner.Execute(chosen);

        Assert.Equal(1, r.Removed);
        Assert.Equal([("TERMSRV/server", CredentialKind.DomainPassword)], store.Deleted);
        Assert.Equal(2, store.Items.Count);
        Assert.Contains(store.Items, c => c.Target == "keep-me");
    }

    [Theory]
    [InlineData("MicrosoftAccount:user=x@example.com", true)]
    [InlineData("WindowsLive:target=virtualapp/didlogical", true)]
    [InlineData("MicrosoftOffice16_Data:SSPI:x@example.com", true)]
    [InlineData("OneDrive Cached Credential Business - Business1", true)]
    [InlineData("msteams_adalsso/adal_context_0", true)]
    [InlineData("SSO_POP_Device", true)]
    [InlineData("Xbl|DeviceKey", true)]
    [InlineData("git:https://github.com", false)]
    [InlineData("TERMSRV/server", false)]
    [InlineData(@"\\192.168.2.10", false)]
    public void Critical_entries_are_marked(string target, bool critical) =>
        Assert.Equal(critical, C(target).Critical);

    [Fact]
    public void Failed_delete_is_reported_and_others_continue()
    {
        var store = new ThrowingStore();
        var items = new CredentialsSource(store).Find(TraceContext.ForAll()).ToList();
        var r = TraceCleaner.Execute(items);
        Assert.Equal(1, r.Removed);
        Assert.Single(r.Failed);
    }

    private sealed class ThrowingStore : ICredentialStore
    {
        public IReadOnlyList<CredentialInfo> List() => [C("bad"), C("good")];
        public void Delete(string target, CredentialKind kind)
        {
            if (target == "bad") throw new System.ComponentModel.Win32Exception(5);
        }
    }
}

/// <summary>
/// ИСТИНСКИ Credential Manager: записва пробен запис с уникално име MaxaWipeTest_… и измислена парола,
/// намира го, трие го и проверява, че го няма. Други записи не се пипат. Пуска се само изрично
/// (dotnet test --filter Category=LiveCredential).
/// </summary>
[Trait("Category", "LiveCredential")]
public class CredentialLiveTests(ITestOutputHelper log)
{
    [Fact]
    public void Round_trip_with_a_test_credential()
    {
        var target = "MaxaWipeTest_" + Guid.NewGuid().ToString("N")[..8];
        var store = new WindowsCredentialStore();
        int before = store.List().Count;
        Write(target, "maxawipe-test", "измислена-парола-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            var item = new CredentialsSource(store).Find(TraceContext.ForAll()).Single(i => i.Detail == target);
            var ci = Assert.IsType<CredentialInfo>(item.Tag);
            Assert.Equal("maxawipe-test", ci.User);
            Assert.Equal(CredentialKind.Generic, ci.Kind);
            Assert.False(item.Recommended);

            var r = TraceCleaner.Execute([item]);
            Assert.Equal(1, r.Removed);
            Assert.DoesNotContain(store.List(), c => c.Target == target);
            Assert.Equal(before, store.List().Count);
            log.WriteLine($"OK: записът е създаден, намерен и изтрит; общо записи преди/след: {before}/{store.List().Count}");
        }
        finally { CredDeleteW(target, 1, 0); } // ако тестът е паднал по средата
    }

    private static void Write(string target, string user, string password)
    {
        var blob = System.Text.Encoding.Unicode.GetBytes(password);
        var p = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, p, blob.Length);
            var c = new CREDENTIAL
            {
                Type = 1, TargetName = target, UserName = user, Persist = 2,
                CredentialBlobSize = blob.Length, CredentialBlob = p,
            };
            if (!CredWriteW(ref c, 0)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref CREDENTIAL c, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, int type, int flags);
}

/// <summary>На сухо на този компютър: САМО брой записи по вид – без имената. Нищо не се трие.</summary>
[Trait("Category", "DryRun")]
public class CredentialDryRunTests(ITestOutputHelper log)
{
    [Fact]
    public void Count_by_kind_only()
    {
        var list = new WindowsCredentialStore().List();
        log.WriteLine($"Общо записи: {list.Count}, с ⚠ (акаунти): {list.Count(c => c.Critical)}");
        foreach (var g in list.GroupBy(c => c.Kind).OrderBy(g => g.Key))
            log.WriteLine($"  {g.Key}: {g.Count()}");
    }
}
