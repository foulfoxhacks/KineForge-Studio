// SPDX-License-Identifier: Apache-2.0
using Avalonia.Controls;
using KineForge.Common.Model;
using KineForge.Studio.ViewModels;

namespace KineForge.Studio.Views;

public partial class OnboardingView : UserControl
{
    private OnboardingViewModel? _vm;
    public OnboardingView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.PoseArrived -= OnPose;
            _vm = DataContext as OnboardingViewModel;
            if (_vm != null) _vm.PoseArrived += OnPose;
        };
    }
    private void OnPose(PoseSnapshot s) => Skeleton.Update(s);
}
