// SPDX-License-Identifier: Apache-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml;
using KineForge.Studio.ViewModels;
using KineForge.Studio.Views;

namespace KineForge.Studio;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(desktop.Args ?? Array.Empty<string>());
            var window = new MainWindow { DataContext = vm };
            if (vm.Settings.StartMinimized && !(desktop.Args?.Contains("--show") ?? false)) window.WindowState = WindowState.Minimized;
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => vm.Shutdown();
            _ = vm.InitializeAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Maps FooViewModel -> FooView by naming convention.</summary>
public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? data)
    {
        if (data == null) return null;
        var name = data.GetType().FullName!.Replace(".ViewModels.", ".Views.").Replace("ViewModel", "View");
        var type = Type.GetType(name);
        return type != null ? (Control)Activator.CreateInstance(type)! : new TextBlock { Text = "Missing view: " + name };
    }
    public bool Match(object? data) => data is PageViewModel or OnboardingViewModel;
}
