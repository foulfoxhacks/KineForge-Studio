// SPDX-License-Identifier: Apache-2.0
using Avalonia.Controls;
using KineForge.Studio.ViewModels;

namespace KineForge.Studio.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { if (DataContext is MainViewModel vm) vm.Top = this; };
    }
}
