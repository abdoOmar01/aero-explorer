using System.IO;
using System.Windows.Media;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroExplorer.ViewModels;

/// <summary>A file, folder or drive shown in the file list.</summary>
public partial class FileItemViewModel : ObservableObject
{
    private readonly TabViewModel _owner;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;

    [ObservableProperty] private string name = "";
    [ObservableProperty] private string fullPath = "";
    [ObservableProperty] private ImageSource? icon;
    [ObservableProperty] private string typeName = "";
    [ObservableProperty] private long size;
    [ObservableProperty] private DateTime modified;
    [ObservableProperty] private string sizeText = "";
    [ObservableProperty] private string modifiedText = "";
    [ObservableProperty] private bool isEditing;
    [ObservableProperty] private bool isDropTarget;

    /// <summary>For search results: the folder they're in, relative to the searched folder.</summary>
    [ObservableProperty] private string folderText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsDimmed))]
    private bool isHidden;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsDimmed))]
    private bool isCut;

    public FileItemViewModel(FileEntry entry, TabViewModel owner)
    {
        _owner = owner;
        IsDirectory = entry.IsDirectory;
        IsDrive = entry.IsDrive;
        Icon = entry.Icon;
        Apply(entry);
    }

    public bool IsDirectory { get; }
    public bool IsDrive { get; }

    /// <summary>Hidden and cut items are drawn faded, like in Explorer.</summary>
    public bool IsDimmed => IsHidden || IsCut;

    /// <summary>Set once the item has left the list, so queued icon/thumbnail work for it is skipped.</summary>
    public bool IsDetached { get; private set; }

    public void Detach() => IsDetached = true;

    /// <summary>Folders use the app's own large folder artwork instead of a shell thumbnail.</summary>
    private bool UsesFolderArt => IsDirectory && !IsDrive;

    public bool HasThumbnail => UsesFolderArt || _thumbnail != null;

    /// <summary>
    /// Large-icons image. Loaded lazily on first read, so with a virtualized list only items
    /// that actually scroll into view are ever fetched.
    /// </summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (UsesFolderArt) return FolderIcons.Get(FullPath, large: true);
            if (!_thumbnailRequested && !IsDetached)
            {
                _thumbnailRequested = true;
                _owner.RequestThumbnail(this);
            }
            return _thumbnail;
        }
    }

    public void SetThumbnail(ImageSource image)
    {
        _thumbnail = image;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(HasThumbnail));
    }

    /// <summary>Refreshes this item in place from a new listing, keeping its row and selection.</summary>
    public void Update(FileEntry entry)
    {
        bool contentChanged = entry.Modified != Modified || entry.Size != Size;
        Apply(entry);
        if (contentChanged && _thumbnailRequested)
        {
            _thumbnailRequested = false;
            OnPropertyChanged(nameof(Thumbnail));
        }
    }

    private void Apply(FileEntry entry)
    {
        Name = entry.Name;
        FullPath = entry.FullPath;
        TypeName = entry.TypeName;
        Size = entry.Size;
        Modified = entry.Modified;
        IsHidden = (entry.Attributes & FileAttributes.Hidden) != 0;
        SizeText = entry.SizeDisplay ?? (IsDirectory ? "" : Formatting.SizeInKb(entry.Size));
        ModifiedText = entry.Modified == default ? "" : entry.Modified.ToString("g");
    }
}
