namespace DeskLink.Host.Input;

internal interface IInputInjector
{
	// absolute virtual-desktop pixel coordinates
	void MoveMouse(int x, int y);
	void MouseButton(MouseButton button, bool down);
	void MouseWheel(int delta, bool horizontal);
	void Key(int virtualKey, bool down);
	void Text(string text);
	
	// releases everything currently held (session end/disconnect)
	void ReleaseAll();
}
