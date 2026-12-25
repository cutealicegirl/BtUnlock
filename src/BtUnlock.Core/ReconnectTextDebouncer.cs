using System;

namespace BtUnlock.Core;

/// <summary>
/// 纯文本去抖器：原始「正在重连」信号必须连续保持 ShowDelaySec 才显示文案，
/// 文案显示后至少保持 MinHoldSec 才允许隐藏。只影响文字呈现，不参与在场判定或解锁放行。
/// </summary>
public sealed class ReconnectTextDebouncer
{
    public const double DefaultShowDelaySec = 3.0;
    public const double DefaultMinHoldSec = 2.0;

    private readonly double _showDelaySec;
    private readonly double _minHoldSec;
    private bool _visible;
    private DateTime _rawSince = DateTime.MinValue;
    private DateTime _shownAt = DateTime.MinValue;

    public ReconnectTextDebouncer(double showDelaySec = DefaultShowDelaySec,
                                  double minHoldSec = DefaultMinHoldSec)
    {
        _showDelaySec = Math.Max(0, showDelaySec);
        _minHoldSec = Math.Max(0, minHoldSec);
    }

    public bool Visible => _visible;

    public bool Step(bool raw, DateTime now)
    {
        if (!_visible)
        {
            if (raw)
            {
                if (_rawSince == DateTime.MinValue) _rawSince = now;
                if ((now - _rawSince).TotalSeconds >= _showDelaySec)
                {
                    _visible = true;
                    _shownAt = now;
                }
            }
            else
            {
                _rawSince = DateTime.MinValue;
            }
        }
        else
        {
            if (raw)
            {
                _rawSince = now;
            }
            else if ((now - _shownAt).TotalSeconds >= _minHoldSec)
            {
                _visible = false;
                _rawSince = DateTime.MinValue;
            }
        }
        return _visible;
    }

    public void Reset()
    {
        _visible = false;
        _rawSince = DateTime.MinValue;
        _shownAt = DateTime.MinValue;
    }
}
