using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Sts2Launcher.Models;

/// <summary>下载管理里的一个下载任务：排队中 / 下载中 / 刚结束。绑定到右上角浮层列表。</summary>
public sealed class DownloadTask : INotifyPropertyChanged
{
    private string _name = "";
    private string _source = "";
    private string _status = "准备中…";
    private bool _indeterminate = true;
    private bool _done;
    private bool _queued;
    private int _queuePosition;

    public string Name { get => _name; set { _name = value; OnPropertyChanged(); } }
    public string Source { get => _source; set { _source = value; OnPropertyChanged(); } }
    public string Status { get => _status; set { _status = value; OnPropertyChanged(); } }
    public bool Indeterminate { get => _indeterminate; set { _indeterminate = value; OnPropertyChanged(); } }
    public bool Done { get => _done; set { _done = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowProgress)); } }

    /// <summary>还在队列里等前一个下完。排队中不显示进度条，显示「取消排队」。</summary>
    public bool Queued
    {
        get => _queued;
        set
        {
            if (_queued == value) return;
            _queued = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowProgress));
            OnPropertyChanged(nameof(CanCancel));
        }
    }

    /// <summary>排队序号（1 表示下一个开始），0 表示不在排队。</summary>
    public int QueuePosition
    {
        get => _queuePosition;
        set { if (_queuePosition == value) return; _queuePosition = value; OnPropertyChanged(); }
    }

    public bool ShowProgress => !_queued && !_done;
    public bool CanCancel => _queued && !_done;

    public DateTime Started { get; } = DateTime.Now;
    public CancellationTokenSource Cts { get; } = new();

    /// <summary>对应的下载页卡片，用于去重和回填「已下载」状态（不参与绑定）。</summary>
    public object? Payload { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
