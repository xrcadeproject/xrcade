using System;
using Xrcade.Settings;

namespace Xrcade.IoBoard;

/// <summary>
/// One button of a cabinet's I/O board for a part that can press it. Connected from the start, so that
/// the first press arrives at once. Main thread only.
/// </summary>
public sealed class HeldBoardButton : IDisposable
{
    private readonly string _cabinetId;
    private readonly int _player, _bit;
    private readonly bool _isCoin, _activeLow;
    private IoBoardService.Lease _lease;
    private bool _down;

    /// <param name="button">A name of <see cref="IoBoardButtons"/> or a bit number.</param>
    public HeldBoardButton(string cabinetId, int player, string button, bool activeLow)
    {
        _cabinetId = cabinetId;
        _player = Math.Clamp(player, 1, IoBoardLink.Players);
        _isCoin = IoBoardButtons.IsCoin(button);
        _bit = IoBoardButtons.BitOf(button);
        _activeLow = activeLow;
        if (!_isCoin && _bit < 0)
        {
            IoBoardService.Log($"\"{button}\" is no button of the I/O board; use {IoBoardButtons.InspectorHint.Replace(",", ", ")} or a number from 0 to 15", true);
            return;
        }
        _lease = IoBoardService.OfCabinet(cabinetId);
        Config.Changed += OnConfigChanged;
    }

    /// <summary>Pressed twice counts once. A coin goes in with the press.</summary>
    public void Press()
    {
        if (_down)
            return;
        _down = true;
        if (_isCoin)
            _lease?.Link.InsertCoin(_player);
        else
            Hold(true);
    }

    public void Release()
    {
        if (!_down)
            return;
        _down = false;
        Hold(false);
    }

    private void Hold(bool down)
    {
        if (_isCoin || _lease == null)
            return;
        if (down) _lease.Link.Press(_player, _bit, _activeLow);
        else _lease.Link.Release(_player, _bit, _activeLow);
    }

    private void OnConfigChanged(string path)
    {
        if (!IoBoardService.Affects(path, _cabinetId))
            return;
        if (_down) Hold(false);
        var old = _lease;
        _lease = IoBoardService.OfCabinet(_cabinetId);
        old?.Dispose();
        if (_down) Hold(true);
    }

    public void Dispose()
    {
        Release();
        Config.Changed -= OnConfigChanged;
        _lease?.Dispose();
        _lease = null;
    }
}
