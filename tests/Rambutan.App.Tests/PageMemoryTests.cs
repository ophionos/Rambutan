using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Rambutan.App.Tests;

/// <summary>
/// A page that is left must be collectable. A Viewbox, which each icon is drawn in,
/// stays reachable from the window for good when a style's selector asks for any
/// control under an ancestor's class (AvaloniaUI/Avalonia#23208), and its page with it.
/// </summary>
public class PageMemoryTests
{
    [Fact]
    public void APageWithAnIcon_IsCollectedOnceItIsLeft() => Headless.Run(() =>
    {
        ShellResources.Ensure();
        var host = new ContentControl();
        var window = new Window { Width = 300, Height = 200, Content = host };
        window.Show();

        var left = Enumerable.Range(0, 5).Select(_ => ShowAndLeave(host)).ToList();
        for (var i = 0; i < 3; i++)
        {
            Render(host);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Equal(0, left.Count(page => page.IsAlive));
        window.Close();
    });

    // A method of its own, so no local keeps the page.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ShowAndLeave(ContentControl host)
    {
        var icon = new PathIcon { Data = Geometry.Parse("M0,0 L8,0 L8,8 Z") };
        var page = new StackPanel { Children = { new Button { Content = icon } } };
        host.Content = page;
        Render(host);
        host.Content = null;
        Render(host);
        return new WeakReference(page);
    }

    private static void Render(Control control)
    {
        control.UpdateLayout();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void NoStyle_AsksForAnyControlUnderAnAncestorsClass()
    {
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(AppSources(), "*.axaml", SearchOption.AllDirectories))
        {
            foreach (Match style in Regex.Matches(File.ReadAllText(file), "<Style\\s+Selector=\"([^\"]*)\""))
            {
                found.AddRange(style.Groups[1].Value.Split(',')
                    .Where(selector => Regex.IsMatch(selector, @"\.\w[^>]*\s:is\(Control\)"))
                    .Select(selector => $"{Path.GetFileName(file)}: {selector.Trim()}"));
            }
        }
        Assert.Empty(found);
    }

    private static string AppSources()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Rambutan.slnx")))
                return Path.Combine(dir.FullName, "src", "Rambutan.App");
        }
        throw new InvalidOperationException("Can't find the repository root from " + AppContext.BaseDirectory);
    }
}
