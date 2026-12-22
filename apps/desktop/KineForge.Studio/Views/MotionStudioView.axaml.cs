// SPDX-License-Identifier: Apache-2.0
using Avalonia.Controls;
using KineForge.Studio.ViewModels;

namespace KineForge.Studio.Views;

public partial class MotionStudioView : UserControl
{
    private MotionStudioViewModel? _vm;
    public MotionStudioView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) { _vm.PoseArrived -= Skeleton.Update; _vm.GhostChanged -= Skeleton.SetGhost; }
            _vm = DataContext as MotionStudioViewModel;
            if (_vm != null) { _vm.PoseArrived += Skeleton.Update; _vm.GhostChanged += Skeleton.SetGhost; }
        };
    }
}
