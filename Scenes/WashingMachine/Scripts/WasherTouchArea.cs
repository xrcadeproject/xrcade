using Godot;
using System;
using System.Collections.Generic;
using System.Linq;


public partial class WasherTouchArea : Area3D
{
	[Export]
	public WasherTouchSerial touchSerial;
	private WasherTouchSerial.TouchArea touchAarea;
	private int insideColliderCount = 0;
	public override void _Ready()
	{
		this.AreaEntered += OnTochEntered; 
		this.AreaExited += OnTochExited;
		touchAarea = (WasherTouchSerial.TouchArea)Enum.Parse(typeof(WasherTouchSerial.TouchArea), this.Name);
	}

	private void OnTochEntered(Area3D area)
	{
		insideColliderCount += 1;
		if (touchSerial != null)
			touchSerial.ChangeTouch(touchAarea, true);

		if (area.Name.ToString()[0] == 'L')
			XRHaptic.instance?.SendHapticPulse(XRHaptic.Hand.Left, XRHaptic.HapticType.Touch);
		else if (area.Name.ToString()[0] == 'R')
			XRHaptic.instance?.SendHapticPulse(XRHaptic.Hand.Right, XRHaptic.HapticType.Touch);
	}

	private void OnTochExited(Area3D area)
	{
		insideColliderCount -= 1;
        if (insideColliderCount <= 0)
        {
			if (touchSerial != null)
            	touchSerial.ChangeTouch(touchAarea, false);
    			insideColliderCount = 0;
        }
	}
	
}
