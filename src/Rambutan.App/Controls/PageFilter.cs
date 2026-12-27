using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace Rambutan.App.Controls;

/// <summary>
/// Marks a page's own filter field, which Ctrl+F focuses while it shows:
/// <code>
/// &lt;TextBox controls:PageFilter.IsField="True" … /&gt;
/// </code>
/// </summary>
public static class PageFilter
{
    public static readonly AttachedProperty<bool> IsFieldProperty =
        AvaloniaProperty.RegisterAttached<TextBox, bool>("IsField", typeof(PageFilter));

    public static bool GetIsField(TextBox box) => box.GetValue(IsFieldProperty);

    public static void SetIsField(TextBox box, bool value) => box.SetValue(IsFieldProperty, value);

    /// <summary>Focuses the filter field shown under <paramref name="page"/>, its
    /// text selected; false when it shows none.</summary>
    public static bool Focus(Visual page)
    {
        var field = page.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(box => GetIsField(box) && box.IsEffectivelyVisible && box.IsEffectivelyEnabled);
        if (field is null || !field.Focus(NavigationMethod.Tab))
            return false;
        field.SelectAll();
        return true;
    }
}
