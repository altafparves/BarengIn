using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using BarengIn.Desktop.Logic;
using BarengIn.Desktop.Models;
using BarengIn.Desktop.Views;

namespace BarengIn.Desktop.Tests;

[Collection("AppDbSerial")]
public class RedesignTests
{
    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "barengin-ktm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void KtmStore_SavesByNim_AndFindsItAgain()
    {
        string store = NewTempDir();
        string source = Path.Combine(NewTempDir(), "my ktm.JPG");
        File.WriteAllBytes(source, new byte[] { 1, 2, 3 });
        string? prev = Environment.GetEnvironmentVariable("BARENGIN_KTM_DIR");
        try
        {
            Environment.SetEnvironmentVariable("BARENGIN_KTM_DIR", store);

            string? saved = KtmStore.Save("24/599999/TK/59999", source);

            Assert.NotNull(saved);
            Assert.Equal(Path.Combine(store, "24_599999_TK_59999.jpg"), saved);
            Assert.Equal(saved, KtmStore.Find("24/599999/TK/59999", "my ktm.JPG"));
            Assert.Null(KtmStore.Find("24/000000/TK/00000", "missing.png"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("BARENGIN_KTM_DIR", prev);
        }
    }

    [Fact]
    public void KtmStore_IgnoresMissingSource()
    {
        Assert.Null(KtmStore.Save("24/1", null));
        Assert.Null(KtmStore.Save("24/1", "/no/such/file.png"));
    }

    [AvaloniaFact]
    public void Admin_ReviewQueue_ShowsOnlyPending_AndMovesToNextAfterVerify()
    {
        AppDb.ResetAvailabilityCache();
        AppSession.Reset();
        AppSession.SignIn("ADMIN/01", "Admin");
        var admin = new AdminWindow();
        admin.Show();
        admin.Layout();

        var queue = admin.Find<ListBox>("lvQueue");
        var pending = queue.ItemsSource!.Cast<AdminUserItem>().ToList();
        Assert.NotEmpty(pending);
        Assert.All(pending, u => Assert.True(u.IsPending));
        var first = Assert.IsType<AdminUserItem>(queue.SelectedItem);
        Assert.Same(pending[0], first);
        Assert.Equal(first.FullName, admin.Find<TextBlock>("lblReviewName").Text);

        admin.Click("btnVerifySelected");
        admin.Layout();

        Assert.Equal("Verified", first.Status);
        var after = queue.ItemsSource!.Cast<AdminUserItem>().ToList();
        Assert.DoesNotContain(first, after);
        if (after.Count > 0)
        {
            Assert.Same(after[0], queue.SelectedItem);
        }
    }

    [AvaloniaFact]
    public void KtmViewer_WithoutPhoto_ShowsMessageInsteadOfCrashing()
    {
        var viewer = new KtmViewerWindow("KTM · Test", null);
        viewer.Show();
        viewer.Layout();
        Assert.True(viewer.Find<TextBlock>("lblNoImage").IsVisible);
        Assert.False(viewer.Find<Button>("btnOpenExternal").IsEnabled);
        viewer.Close();
    }
}
