// SPDX-License-Identifier: Apache-2.0
using Avalonia.Controls;
using KineForge.Common.Model;
using KineForge.Studio.ViewModels;

namespace KineForge.Studio.Views;

public partial class LiveTrackingView : UserControl
{
    private LiveTrackingViewModel? _vm;
    public LiveTrackingView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) { _vm.PoseArrived -= OnPose; _vm.OverlayArrived -= Skeleton.SetOverlay; _vm.ClearTrailsRequested -= Skeleton.ClearTrails; _vm.ResetViewRequested -= Skeleton.ResetCamera; }
            _vm = DataContext as LiveTrackingViewModel;
            if (_vm != null) { _vm.PoseArrived += OnPose; _vm.OverlayArrived += Skeleton.SetOverlay; _vm.ClearTrailsRequested += Skeleton.ClearTrails; _vm.ResetViewRequested += Skeleton.ResetCamera; }
        };
    }
    private void OnPose(PoseSnapshot s) => Skeleton.Update(s);
}
