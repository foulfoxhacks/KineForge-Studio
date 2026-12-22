// SPDX-License-Identifier: Apache-2.0
using Avalonia.Controls;
using Avalonia.Interactivity;
using KineForge.Studio.ViewModels;

namespace KineForge.Studio.Views;

public partial class DiscordView : UserControl
{
    public DiscordView() => InitializeComponent();
    private void OpenPortal(object? sender, RoutedEventArgs e) => MainViewModel.OpenUrl("https://discord.com/developers/applications");
}
