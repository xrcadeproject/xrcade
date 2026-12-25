using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Xrcade.Cabinets;
using Xrcade.IoBoard;
using Xrcade.Settings;

public partial class Area3DToKeyPress : Area3D, Xrcade.Api.ISharedButton
{
	[Export]
	public VirtualKeyCode Key = VirtualKeyCode.RETURN;
	[Export	]
	public VirtualKeyCode Key2 = VirtualKeyCode.NULL;
	[Export]
	public VirtualKeyCode Key3 = VirtualKeyCode.NULL;
	[Export]
	public VirtualKeyCode Key4 = VirtualKeyCode.NULL;

	/// <summary>Button of the game's I/O board to press as well: Test, Service, Start, Coin, VolumeUp,
	/// VolumeDown or a bit number from 0 to 15. Empty: none. For the board alone set the keys to NULL.</summary>
	[Export]
	public string BoardButton = "";
	/// <summary>1 or 2; for Coin the slot.</summary>
	[Export(PropertyHint.Range, "1,2")]
	public int BoardPlayer = 1;
	/// <summary>On for a button that the game sees as pressed when its bit is 0.</summary>
	[Export]
	public bool BoardActiveLow = false;

	private HeldBoardButton _boardButton;
	private int insideColliderCount = 0;
	private string _section;

	/// <summary>The program of the cabinet this button belongs to.</summary>
	private string Game => string.IsNullOrEmpty(_section) ? "" : GameProgram.Of(_section);

	public override void _Ready()
	{
		this.AreaEntered += OnTochEntered; 
		this.AreaExited += OnTochExited;
		_section = Owner?.GetChildren().OfType<ISettingsPage>().FirstOrDefault()?.SettingsSection ?? CabinetContext.IdOf(this);
		if (!string.IsNullOrEmpty(BoardButton))
			_boardButton = new HeldBoardButton(_section, BoardPlayer, BoardButton.Trim(), BoardActiveLow);
	}

	/// <summary>A hand is on the button.</summary>
	public bool IsTouched => insideColliderCount > 0;

	/// <summary>On while the game runs on another PC: nothing is pressed on this one.</summary>
	public bool GameIsElsewhere
	{
		get => _gameIsElsewhere;
		set { _gameIsElsewhere = value; UpdateHeld(); }
	}

	/// <summary>Another player presses the button, on their PC.</summary>
	public bool HeldByOther
	{
		get => _heldByOther;
		set { _heldByOther = value; UpdateHeld(); }
	}

	private bool _gameIsElsewhere, _heldByOther, _held;

	/// <summary>Cabinets can be removed while a hand is on a button: do not leave its keys held down.</summary>
	public override void _ExitTree()
	{
		insideColliderCount = 0;
		HeldByOther = false;
		_boardButton?.Dispose();
		_boardButton = null;
	}

	/// <summary>Changes the main key at runtime (settings panel). Releases the old key if it is held.</summary>
	public void SetKey(VirtualKeyCode key)
	{
		if (key == Key)
			return;
		if (_held)
		{
			Send(Key, false);
			Send(key, true);
		}
		Key = key;
	}

	/// <summary>The same with the name of a key, see docs/api.md.</summary>
	public void SetKeyByName(string key) => SetKey(Xrcade.Api.KeyCodes.Parse(key));

	private void UpdateHeld()
	{
		bool held = _heldByOther || (IsTouched && !_gameIsElsewhere);
		if (held == _held)
			return;
		_held = held;
		if (held)
			_boardButton?.Press();
		else
			_boardButton?.Release();
		foreach (var key in new[] { Key, Key2, Key3, Key4 })
			Send(key, held);
	}

	private void Send(VirtualKeyCode key, bool down)
	{
		// Without a game the key would go to whatever window is in front.
		if (!Xrcade.Api.KeyCodes.IsUsable(key) || (down && Game.Length == 0))
			return;
		if (down)
			EmulateKeyboard.PressKey(key, Game);
		else
			EmulateKeyboard.ReleaseKey(key, Game);
	}

	private void OnTochEntered(Area3D area)
	{
		insideColliderCount += 1;
		UpdateHeld();
		Vibrate(area, XRHaptic.HapticType.Heavy);
		GD.Print(this.Name + " Entered" + "with " + area.Name);
	}

	private void OnTochExited(Area3D area)
	{
		insideColliderCount = Math.Max(0, insideColliderCount - 1);
		UpdateHeld();
		Vibrate(area, XRHaptic.HapticType.Medium);
		GD.Print(this.Name + " Exited" + "with " + area.Name);
	}

	private static void Vibrate(Area3D area, XRHaptic.HapticType type)
	{
		if (area.Name.ToString()[0] == 'L')
			XRHaptic.instance?.SendHapticPulse(XRHaptic.Hand.Left, type);
		else if (area.Name.ToString()[0] == 'R')
			XRHaptic.instance?.SendHapticPulse(XRHaptic.Hand.Right, type);
	}
}
