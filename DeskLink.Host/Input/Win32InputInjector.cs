using DeskLink.Host.Interop;

namespace DeskLink.Host.Input;

internal sealed class Win32InputInjector : IInputInjector
{
	private const uint INPUT_MOUSE = 0;
	private const uint INPUT_KEYBOARD = 1;

	private const uint MOUSEEVENTF_MOVE = 0x0001;
	private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
	private const uint MOUSEEVENTF_LEFTUP = 0x0004;
	private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
	private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
	private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
	private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
	private const uint MOUSEEVENTF_XDOWN = 0x0080;
	private const uint MOUSEEVENTF_XUP = 0x0100;
	private const uint MOUSEEVENTF_WHEEL = 0x0800;
	private const uint MOUSEEVENTF_HWHEEL = 0x01000;
	private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
	private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;

	private const uint XBUTTON1 = 0x0001;
	private const uint XBUTTON2 = 0x0002;

	private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
	private const uint KEYEVENTF_KEYUP = 0x0002;
	private const uint KEYEVENTF_UNICODE = 0x0004;
	private const uint MAPVK_VK_TO_VSC_EX = 4;
	private const int VK_LCONTROL = 0xA2;
	private const int VK_RCONTROL = 0xA3;
	private const int VK_C = 0x43;
	private const int VK_V = 0x56;

	private const int SM_XVIRTUALSCREEN = 76;
	private const int SM_YVIRTUALSCREEN = 77;
	private const int SM_CXVIRTUALSCREEN = 78;
	private const int SM_CYVIRTUALSCREEN = 79;
	private const int NORMALIZED_COORD_MAX = 65535;

	private readonly Lock _lock = new();
	private readonly HashSet<int> _keysDown = [];
	private readonly HashSet<MouseButton> _buttonsDown = [];

	public void Key(int virtualKey, bool down)
	{
		if (virtualKey <= 0 || virtualKey > 0xFF)
			return;

		lock (_lock)
		{
			// repeated keydowns are forwarded on purpose so holding a key repeats on the host
			if (down)
				_keysDown.Add(virtualKey);
			else if (!_keysDown.Remove(virtualKey))
				return;

			SendKey(virtualKey, down);
		}
	}

	public void Copy()
	{
		lock (_lock)
			SendCtrlChord(VK_C);
	}

	public void Paste()
	{
		lock (_lock)
			SendCtrlChord(VK_V);
	}

	private void SendCtrlChord(int virtualKey)
	{
		bool controlDown =
			_keysDown.Contains(VK_LCONTROL) ||
			_keysDown.Contains(VK_RCONTROL);

		if (!controlDown)
			SendKey(VK_LCONTROL, true);

		SendKey(virtualKey, true);
		SendKey(virtualKey, false);

		if (!controlDown)
			SendKey(VK_LCONTROL, false);
	}

	public void MouseButton(MouseButton button, bool down)
	{
		if (!TryGetButtonFlags(button, down, out uint flags, out uint mouseData))
			return;

		lock (_lock)
		{
			if (down)
			{
				if (!_buttonsDown.Add(button))
					return;
			}
			else if (!_buttonsDown.Remove(button))
				return;

			SendMouse(0, 0, mouseData, flags);
		}
	}

	public void MouseWheel(int delta, bool horizontal)
	{
		if (delta == 0)
			return;

		SendMouse(0, 0, unchecked((uint)delta), horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL);
	}

	public void MoveMouse(int x, int y)
	{
		int left = NativeMethods.GetSystemMetrics(SM_XVIRTUALSCREEN);
		int top = NativeMethods.GetSystemMetrics(SM_YVIRTUALSCREEN);
		int width = NativeMethods.GetSystemMetrics(SM_CXVIRTUALSCREEN);
		int height = NativeMethods.GetSystemMetrics(SM_CYVIRTUALSCREEN);

		if (width <= 1 || height <= 1)
			return;

		int normalizedX = (int)Math.Round((x - left) * (double)NORMALIZED_COORD_MAX / (width - 1));
		int normalizedY = (int)Math.Round((y - top) * (double)NORMALIZED_COORD_MAX / (height - 1));

		normalizedX = Math.Clamp(normalizedX, 0, NORMALIZED_COORD_MAX);
		normalizedY = Math.Clamp(normalizedY, 0, NORMALIZED_COORD_MAX);

		SendMouse(
			normalizedX,
			normalizedY,
			0,
			MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
		);
	}

	public void ReleaseAll()
	{
		lock (_lock)
		{
			if (_buttonsDown.Count > 0)
			{
				MouseButton[] buttons = _buttonsDown.ToArray();
				_buttonsDown.Clear();

				foreach (MouseButton button in buttons)
					if (TryGetButtonFlags(button, false, out uint flags, out uint mouseData))
						SendMouse(0, 0, mouseData, flags);
			}

			if (_keysDown.Count > 0)
			{
				int[] keys = _keysDown.ToArray();
				_keysDown.Clear();

				foreach (int key in keys)
					SendKey(key, false);
			}
		}
	}

	private static bool TryGetButtonFlags(MouseButton button, bool down, out uint flags, out uint mouseData)
	{
		mouseData = 0;

		switch (button)
		{
			case Input.MouseButton.Left:
				flags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
				return true;
			case Input.MouseButton.Right:
				flags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
				return true;
			case Input.MouseButton.Middle:
				flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
				return true;
			case Input.MouseButton.X1:
				flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
				mouseData = XBUTTON1;
				return true;
			case Input.MouseButton.X2:
				flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
				mouseData = XBUTTON2;
				return true;
			default:
				flags = 0;
				return false;
		}
	}

	private static void SendMouse(int dx, int dy, uint mouseData, uint flags)
	{
		NativeMethods.INPUT input = new()
		{
			type = INPUT_MOUSE,
			Union = new NativeMethods.InputUnion
			{
				Mouse = new NativeMethods.MOUSEINPUT
				{
					dx = dx,
					dy = dy,
					mouseData = mouseData,
					dwFlags = flags,
				},
			},
		};

		NativeMethods.SendInput(input);
	}

	private static void SendKey(int virtualKey, bool down)
	{
		uint scan = NativeMethods.MapVirtualKey((uint)virtualKey, MAPVK_VK_TO_VSC_EX);
		uint high = scan >> 8;
		bool extended = high == 0xE0 || high == 0xE1;

		uint flags = down ? 0 : KEYEVENTF_KEYUP;
		if (extended)
			flags |= KEYEVENTF_EXTENDEDKEY;

		NativeMethods.INPUT input = new()
		{
			type = INPUT_KEYBOARD,
			Union = new NativeMethods.InputUnion
			{
				Keyboard = new NativeMethods.KEYBDINPUT
				{
					wVk = (ushort)virtualKey,
					wScan = 0,
					dwFlags = flags,
				},
			},
		};

		NativeMethods.SendInput(input);
	}

	public void Text(string text)
	{
		if (string.IsNullOrEmpty(text))
			return;

		foreach (char c in text)
		{
			SendUnicode(c, false);
			SendUnicode(c, true);
		}
	}

	private static void SendUnicode(char codeUnit, bool up)
	{
		NativeMethods.INPUT input = new()
		{
			type = INPUT_KEYBOARD,
			Union = new NativeMethods.InputUnion
			{
				Keyboard = new NativeMethods.KEYBDINPUT
				{
					wVk = 0,
					wScan = codeUnit,
					dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0),
				},
			},
		};
		NativeMethods.SendInput(input);
	}
}
