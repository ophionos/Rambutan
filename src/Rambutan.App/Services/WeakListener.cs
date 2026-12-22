using System;
using System.ComponentModel;

namespace Rambutan.App.Services;

/// <summary>
/// Listens to an app-lifetime service for as long as the listener is alive. A page's
/// view model that is made for each visit would otherwise stay in the service's
/// event, and its page with it. Pass <c>static</c> lambdas: one that captured the
/// listener would keep it alive.
/// </summary>
internal static class WeakListener
{
    public static void Listen<TSource, TListener>(
        TSource source, TListener listener,
        Action<TSource, Action> add, Action<TSource, Action> remove, Action<TListener> changed)
        where TSource : class where TListener : class
    {
        var weak = new WeakReference<TListener>(listener);
        add(source, OnChanged);

        void OnChanged()
        {
            if (weak.TryGetTarget(out var target))
                changed(target);
            else
                remove(source, OnChanged);
        }
    }

    /// <summary>As above, for a property change; the name goes to <paramref name="changed"/>.</summary>
    public static void ListenToProperties<TListener>(
        INotifyPropertyChanged source, TListener listener, Action<TListener, string?> changed)
        where TListener : class
    {
        var weak = new WeakReference<TListener>(listener);
        source.PropertyChanged += OnChanged;

        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (weak.TryGetTarget(out var target))
                changed(target, e.PropertyName);
            else
                source.PropertyChanged -= OnChanged;
        }
    }
}
