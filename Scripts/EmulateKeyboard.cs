using Godot;
using System;
using System.Runtime.InteropServices;

public static class EmulateKeyboard
{
	[DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    
	/// <summary>Sends a key down (true) or up. Replaceable, so tests type nothing into the desktop.</summary>
	internal static Action<VirtualKeyCode, bool> Sender = Send;

	/// <param name="game">Executable of the game the key is for: its window gets the key even when another one is in front.</param>
	public static void PressKey(VirtualKeyCode key, string game = "")
	{
		if (KeyGuard.Allows(key))
			Sender(key, true);
		GameKeyboard.Send(game, key, true);
	}

	public static void ReleaseKey(VirtualKeyCode key, string game = "")
	{
		Sender(key, false);
		GameKeyboard.Send(game, key, false);
	}

	private static void Send(VirtualKeyCode key, bool down)
	{
		const uint keyUp = 2;
		keybd_event(System.Convert.ToByte(key), (byte)MapVirtualKey((uint)key, 0), down ? 0 : keyUp, UIntPtr.Zero);
	}

}
