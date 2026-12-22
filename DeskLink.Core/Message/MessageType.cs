namespace DeskLink.Core.Message;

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

	// auth messages, these get used before anything else is allowed through
	AuthChallenge = 11,
	AuthResponse = 12,
	AuthSuccess = 13,
	AuthFailure = 14,

	SelectMonitor = 15,

	MouseWheel = 16,
	TextInput = 17,
	CursorMode = 18,
	ReleaseInputs = 19,
	ClipboardCopy = 20,
	ClipboardPaste = 21,
	ClipboardText = 22,
}
