using System.Windows.Controls;
using AeroExplorer.Services;

namespace AeroExplorer.Views;

/// <summary>Shown over a list without items: why it's empty, and what to do about it.</summary>
public partial class EmptyFolderView : UserControl
{
    public EmptyFolderView()
    {
        InitializeComponent();
        FolderPicture.Source = FolderIcons.Plain(large: true);
    }
}
