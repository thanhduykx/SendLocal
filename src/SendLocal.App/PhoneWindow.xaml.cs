using System.Windows;

namespace SendLocal.App;

public partial class PhoneWindow : Window
{
    public PhoneWindow(PhoneViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
