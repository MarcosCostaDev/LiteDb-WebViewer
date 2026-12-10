using Microsoft.FluentUI.AspNetCore.Components;

namespace LiteDb.WebViewer.Services;

/// <summary>Shared light/dark state between the layout's <c>FluentDesignTheme</c> and the studio.</summary>
public sealed class ThemeState
{
    /// <summary>Raised when <see cref="Mode"/> or <see cref="IsDark"/> changes.</summary>
    public event Action? Changed;

    /// <summary>Gets or sets the requested mode (System follows the OS).</summary>
    public DesignThemeModes Mode { get; private set; } = DesignThemeModes.System;

    /// <summary>Gets whether the dark theme is currently applied.</summary>
    public bool IsDark { get; private set; }

    /// <summary>Sets the requested mode.</summary>
    /// <param name="mode">Mode.</param>
    public void SetMode(DesignThemeModes mode)
    {
        if (Mode == mode) return;
        Mode = mode;
        Changed?.Invoke();
    }

    /// <summary>Records the luminance reported by Fluent UI.</summary>
    /// <param name="isDark">Whether dark is applied.</param>
    public void SetIsDark(bool isDark)
    {
        if (IsDark == isDark) return;
        IsDark = isDark;
        Changed?.Invoke();
    }
}
