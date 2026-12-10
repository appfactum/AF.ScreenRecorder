using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Threading;
using AF.ScreenRecorder.Models;

namespace AF.ScreenRecorder.Services;

/// <summary>
/// Snapshot-based undo/redo. Any change in the project (collections or item properties) is
/// detected automatically; bursts of changes (dragging, typing) are coalesced into one step.
/// </summary>
public sealed class UndoManager
{
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private readonly DispatcherTimer _debounce;
    private readonly Func<Project> _getProject;
    private readonly Action<Project> _restore;
    private string _current = "";
    private bool _pending;
    private int _suppress;

    public event EventHandler? StateChanged;
    /// <summary>Raised immediately for every change (used to refresh UI).</summary>
    public event EventHandler? ProjectChanged;

    public UndoManager(Func<Project> getProject, Action<Project> restore)
    {
        _getProject = getProject;
        _restore = restore;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _debounce.Tick += (_, _) => Commit();
    }

    public bool CanUndo => _undo.Count > 0 || _pending;
    public bool CanRedo => _redo.Count > 0;
    public string CurrentJson { get { Commit(); return _current; } }

    /// <summary>Starts tracking a (new) project and clears history.</summary>
    public void Reset(Project project)
    {
        _undo.Clear();
        _redo.Clear();
        _pending = false;
        _debounce.Stop();
        Attach(project);
        _current = project.ToJson();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Commit()
    {
        _debounce.Stop();
        if (!_pending) return;
        _pending = false;
        var json = _getProject().ToJson();
        if (json == _current) return;
        _undo.Push(_current);
        _redo.Clear();
        _current = json;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        Commit();
        if (_undo.Count == 0) return;
        _redo.Push(_current);
        _current = _undo.Pop();
        RestoreCurrent();
    }

    public void Redo()
    {
        Commit();
        if (_redo.Count == 0) return;
        _undo.Push(_current);
        _current = _redo.Pop();
        RestoreCurrent();
    }

    private void RestoreCurrent()
    {
        _suppress++;
        try
        {
            var p = Project.FromJson(_current);
            Attach(p);
            _restore(p);
        }
        finally { _suppress--; }
        StateChanged?.Invoke(this, EventArgs.Empty);
        ProjectChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- change tracking ----------------

    private Project? _attached;

    private void Attach(Project p)
    {
        if (_attached != null) Detach(_attached);
        _attached = p;
        p.PropertyChanged += OnItemChanged;
        Hook(p.Sources); Hook(p.VideoClips); Hook(p.TextClips); Hook(p.ShapeClips); Hook(p.VoiceClips); Hook(p.CameraClips); Hook(p.AudioClips); Hook(p.ZoomClips); Hook(p.Markers); Hook(p.MusicAutomation);
    }

    private void Detach(Project p)
    {
        p.PropertyChanged -= OnItemChanged;
        Unhook(p.Sources); Unhook(p.VideoClips); Unhook(p.TextClips); Unhook(p.ShapeClips); Unhook(p.VoiceClips); Unhook(p.CameraClips); Unhook(p.AudioClips); Unhook(p.ZoomClips); Unhook(p.Markers); Unhook(p.MusicAutomation);
    }

    private void Hook<T>(System.Collections.ObjectModel.ObservableCollection<T> col) where T : INotifyPropertyChanged
    {
        col.CollectionChanged += OnCollectionChanged;
        foreach (var i in col) i.PropertyChanged += OnItemChanged;
    }

    private void Unhook<T>(System.Collections.ObjectModel.ObservableCollection<T> col) where T : INotifyPropertyChanged
    {
        col.CollectionChanged -= OnCollectionChanged;
        foreach (var i in col) i.PropertyChanged -= OnItemChanged;
    }

    /// <summary>Item and property of the last change (null for collection changes) – lets the editor react selectively.</summary>
    public object? LastChangedItem { get; private set; }
    public string? LastChangedProperty { get; private set; }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        LastChangedItem = null;
        LastChangedProperty = null;
        if (e.OldItems != null)
            foreach (INotifyPropertyChanged i in e.OldItems) i.PropertyChanged -= OnItemChanged;
        if (e.NewItems != null)
            foreach (INotifyPropertyChanged i in e.NewItems) i.PropertyChanged += OnItemChanged;
        if (e.Action == NotifyCollectionChangedAction.Reset && sender is System.Collections.IEnumerable all)
            foreach (INotifyPropertyChanged i in all) { i.PropertyChanged -= OnItemChanged; i.PropertyChanged += OnItemChanged; }
        Changed();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        // runtime-only properties never need an undo step
        if (e.PropertyName is nameof(VideoClip.IsFirst) or nameof(VideoClip.SourceDuration) or nameof(VideoClip.SourceName)
            or nameof(VideoClip.HasSound) or nameof(VideoClip.HasMic) or nameof(VideoClip.HasAudio)
            or nameof(VoiceClip.SourceName) or nameof(VoiceClip.HasEnhancement)) return;
        // derived camera properties ("Height" must only be skipped for camera clips – text boxes store theirs)
        if (sender is CameraClip && e.PropertyName is nameof(CameraClip.CameraAspect) or nameof(CameraClip.Height)
            or nameof(CameraClip.Bounds) or nameof(CameraClip.IsCircle)) return;
        LastChangedItem = sender;
        LastChangedProperty = e.PropertyName;
        Changed();
    }

    private void Changed()
    {
        if (_suppress > 0) return;
        _pending = true;
        _debounce.Stop();
        _debounce.Start();
        ProjectChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
