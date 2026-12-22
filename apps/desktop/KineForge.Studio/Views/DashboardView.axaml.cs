// SPDX-License-Identifier: Apache-2.0
using Avalonia.Controls;
using KineForge.Common.Model;
using KineForge.Studio.ViewModels;

namespace KineForge.Studio.Views;

public partial class DashboardView : UserControl
{
    private DashboardViewModel? _vm;
    public DashboardView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.PoseArrived -= OnPose;
            _vm = DataContext as DashboardViewModel;
            if (_vm != null) _vm.PoseArrived += OnPose;
        };
    }
    private void OnPose(PoseSnapshot s) => Skeleton.Update(s);
}
