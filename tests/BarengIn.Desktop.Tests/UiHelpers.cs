using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace BarengIn.Desktop.Tests;

public static class UiHelpers
{
    public static T Find<T>(this Window w, string name) where T : Control
    {
        return w.FindControl<T>(name) ?? throw new InvalidOperationException("No control named " + name);
    }

    public static void Click(this Window w, string buttonName)
    {
        w.Find<Button>(buttonName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    public static void Press(this Button b)
    {
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    public static void Layout(this Window w)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        w.UpdateLayout();
    }

    /// <summary>
    /// Finds a visible button by its text. When the current screen doesn't have it, tries each tab of the
    /// window's tab bar in turn, the way a user would switch tabs to find it.
    /// </summary>
    public static Button FindButton(this Window w, string content)
    {
        Button? Visible() => w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (b.Content as string) == content && b.IsEffectivelyVisible);

        if (Visible() is { } found)
        {
            return found;
        }

        foreach (var tabs in w.GetVisualDescendants().OfType<TabControl>().ToList())
        {
            var original = tabs.SelectedItem;
            foreach (var item in tabs.Items.OfType<TabItem>().Where(t => t.IsVisible))
            {
                tabs.SelectedItem = item;
                w.UpdateLayout();
                if (Visible() is { } inTab)
                {
                    return inTab;
                }
            }

            tabs.SelectedItem = original;
            w.UpdateLayout();
        }

        throw new InvalidOperationException($"No visible button \"{content}\" on any tab.");
    }
}
