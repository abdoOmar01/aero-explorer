using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AeroExplorer.Controls;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AeroExplorer.ViewModels;

/// <summary>A file, folder or drive shown in the file list.</summary>
public partial class FileItemViewModel : ObservableObject, IFileRow, IVirtualizedItem, IThumbnailOwner
{
    private readonly TabViewModel _owner;
    private ImageSource? _thumbnail;
    private int _thumbnailRequested; // the size asked for, 0 if none was
    private int _thumbnailSize; // the size it was loaded at
    private string? _sizeDisplay;

    [ObservableProperty] private string name = "";
    [ObservableProperty] private string fullPath = "";
    [ObservableProperty] private ImageSource? icon;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DriveText))] private string typeName = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeText))] private long size;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ModifiedText))] private DateTime modified;
    [ObservableProperty] private bool isEditing;
    [ObservableProperty] private bool isDropTarget;

    /// <summary>For drives: how much is in use, 0 to 1, or null if that isn't known.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUsage)), NotifyPropertyChangedFor(nameof(IsNearlyFull))]
    private double? usedFraction;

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
    public bool HasUsage => UsedFraction != null;
    public bool IsNearlyFull => UsedFraction >= FileSystemService.NearlyFull;

    /// <summary>The line below a drive's bar: its free space, or what it is if that isn't known.</summary>
    public string DriveText => SizeText.Length > 0 ? SizeText : TypeName;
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
    /// The picture in icon views. Loaded lazily on first read, so with a virtualized list only items
    /// that actually scroll into view are ever fetched. A smaller one shows until a larger one arrives.
    /// </summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (UsesFolderArt) return FolderIcons.Get(FullPath, large: true);
            int size = _owner.ThumbnailSize;
            if (_thumbnailRequested < size && !IsDetached)
            {
                _thumbnailRequested = size;
                _owner.RequestThumbnail(this, size);
            }
            return _thumbnail;
        }
    }

    /// <summary>Whether the item's tile is in view in an icon view.</summary>
    public bool IsOnScreen { get; private set; }

    public long ThumbnailPixels => _thumbnail is BitmapSource bitmap ? (long)bitmap.PixelWidth * bitmap.PixelHeight : 0;

    /// <summary>The tiles changed size: a thumbnail in view may have to be loaded again, larger.</summary>
    public void OnTileSizeChanged()
    {
        if (IsOnScreen && !UsesFolderArt) OnPropertyChanged(nameof(Thumbnail));
    }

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
        _thumbnailRequested = _thumbnailSize = 0;
    }

    /// <summary>The tile was scrolled past before its thumbnail's turn came.</summary>
    public void CancelThumbnailRequest()
    {
        _thumbnailRequested = _thumbnailSize;
        if (IsOnScreen) OnPropertyChanged(nameof(Thumbnail)); // it's back already: ask again
    }

    public void SetThumbnail(ImageSource image, int size)
    {
        if (size < _thumbnailSize) return; // a larger one got here first
        _thumbnail = image;
        _thumbnailSize = size;
        if (!IsOnScreen && !IsDetached) _owner.Main.Thumbnails.LeftScreen(this);
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(HasThumbnail));
    }

    /// <summary>Refreshes this item in place from a new listing, keeping its row and selection.</summary>
    public void Update(FileEntry entry)
    {
        bool contentChanged = entry.Modified != Modified || entry.Size != Size;
        Apply(entry);
        if (contentChanged && _thumbnailRequested > 0)
        {
            _thumbnailRequested = _thumbnailSize = 0;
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
        UsedFraction = entry.UsedFraction;
        IsHidden = (entry.Attributes & FileAttributes.Hidden) != 0;
        if (_sizeDisplay != entry.SizeDisplay)
        {
            _sizeDisplay = entry.SizeDisplay;
            OnPropertyChanged(nameof(SizeText));
            OnPropertyChanged(nameof(DriveText));
        }
    }

    /// <summary>What screen readers call it.</summary>
    public override string ToString() => Name;
}
