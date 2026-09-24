namespace DeskLink.Core;

public enum MessageType : byte
{
	Hello = 1,
	Welcome = 2,
    HostInfo = 3,
    StartSession = 4,
    ScreenInfo = 5,
    ScreenFrame = 6,
    MouseMove = 7,
    MouseButton = 8,
    Keyboard = 9,
    Disconnect = 10,
}
