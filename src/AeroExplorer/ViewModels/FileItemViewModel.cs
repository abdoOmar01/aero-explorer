using System.IO;
using System.Windows.Media;
using AeroExplorer.Controls;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroExplorer.ViewModels;

/// <summary>A file, folder or drive shown in the file list.</summary>
public partial class FileItemViewModel : ObservableObject, IFileRow, IVirtualizedItem, IThumbnailOwner
{
    private readonly TabViewModel _owner;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;
    private string? _sizeDisplay;

    [ObservableProperty] private string name = "";
    [ObservableProperty] private string fullPath = "";
    [ObservableProperty] private ImageSource? icon;
    [ObservableProperty] private string typeName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeText))] private long size;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ModifiedText))] private DateTime modified;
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

    // Formatted when a row is shown, not for every file of a large folder.
    public string SizeText => _sizeDisplay ?? (IsDirectory ? "" : Formatting.SizeInKb(Size));
    public string ModifiedText => Modified == default ? "" : Modified.ToString("g");

    /// <summary>Hidden and cut items are drawn faded, like in Explorer.</summary>
    public bool IsDimmed => IsHidden || IsCut;

    /// <summary>Set once the item has left the list, so queued icon/thumbnail work for it is skipped.</summary>
    public bool IsDetached { get; private set; }

    public void Detach()
    {
        IsDetached = true;
        _owner.Main.Thumbnails.Forget(this);
    }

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

    /// <summary>Whether the item's tile is in view in Large icons.</summary>
    public bool IsOnScreen { get; private set; }

    public void OnRealized()
    {
        IsOnScreen = true;
        _owner.Main.Thumbnails.Forget(this);
    }

    public void OnVirtualized()
    {
        IsOnScreen = false;
        if (_thumbnail != null && !IsDetached) _owner.Main.Thumbnails.LeftScreen(this);
    }

    /// <summary>Lets go of the image; it loads again when the tile next comes into view.</summary>
    public void ReleaseThumbnail()
    {
        _thumbnail = null;
        _thumbnailRequested = false;
    }

    /// <summary>The tile was scrolled past before its thumbnail's turn came.</summary>
    public void CancelThumbnailRequest()
    {
        if (_thumbnail != null) return;
        _thumbnailRequested = false;
        if (IsOnScreen) OnPropertyChanged(nameof(Thumbnail)); // it's back already: ask again
    }

    public void SetThumbnail(ImageSource image)
    {
        if (!IsOnScreen && !IsDetached) _owner.Main.Thumbnails.LeftScreen(this);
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
        if (_sizeDisplay != entry.SizeDisplay)
        {
            _sizeDisplay = entry.SizeDisplay;
            OnPropertyChanged(nameof(SizeText));
        }
    }

    /// <summary>What screen readers call it.</summary>
    public override string ToString() => Name;
}
