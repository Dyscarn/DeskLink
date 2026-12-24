const canvas = document.getElementById("screen");
const ctx = canvas.getContext("2d");
const stage = document.getElementById("stage");
const statusEl = document.getElementById("status");
const fsStatusEl = document.getElementById("fs-status");
const statsEl = document.getElementById("stats");
const placeholder = document.getElementById("placeholder");
const monitorEl = document.getElementById("monitor");
const keyboardSink = document.getElementById("keyboard-sink");
const cursorModeEl = document.getElementById("cursor-mode");
const fullscreenBtn = document.getElementById("fullscreen-btn");
const exitFullscreenBtn = document.getElementById("exit-fullscreen-btn");
const exitFullscreenResizeEl = document.getElementById("exit-fullscreen-resize");
const changeHostBtn = document.getElementById("change-host-btn");
const hostsEl = document.getElementById("discovered-hosts");
const manualConnectForm = document.getElementById("manual-connect");
const manualHostInput = document.getElementById("manual-host");
const pickerMessage = document.getElementById("picker-message");
const promptPanel = document.getElementById("prompt-panel");
const promptText = document.getElementById("prompt-text");
const fingerprintPrompt = document.getElementById("fingerprint-prompt");
const fingerprintValue = document.getElementById("fingerprint-value");
const fingerprintAcceptBtn = document.getElementById("fingerprint-accept");
const fingerprintRejectBtn = document.getElementById("fingerprint-reject");
const pinPromptForm = document.getElementById("pin-prompt");
const pinInput = document.getElementById("pin-input");

const WHEEL_DELTA = 120;
const CLIPBOARD_MAX_BYTES = 64 * 1024;
const CURSOR_MOVE_MS = 500;

// browser event.code -> Windows virtual-key code
const KEY_MAP = {
	Escape: 0x1B,
	Digit1: 0x31,
	Digit2: 0x32,
	Digit3: 0x33,
	Digit4: 0x34,
	Digit5: 0x35,
	Digit6: 0x36,
	Digit7: 0x37,
	Digit8: 0x38,
	Digit9: 0x39,
	Digit0: 0x30,
	Minus: 0xBD,
	Equal: 0xBB,
	Backspace: 0x08,
	Tab: 0x09,
	BracketLeft: 0xDB,
	BracketRight: 0xDD,
	Backslash: 0xDC,
	CapsLock: 0x14,
	Semicolon: 0xBA,
	Quote: 0xDE,
	Backquote: 0xC0,
	Enter: 0x0D,
	Comma: 0xBC,
	Period: 0xBE,
	Slash: 0xBF,
	ShiftLeft: 0xA0,
	ShiftRight: 0xA1,
	ControlLeft: 0xA2,
	ControlRight: 0xA3,
	AltLeft: 0xA4,
	AltRight: 0xA5,
	MetaLeft: 0x5B,
	MetaRight: 0x5C,
	ContextMenu: 0x5D,
	Space: 0x20,
	AltGraph: 0xA5,
	Pause: 0x13,
	PrintScreen: 0x2C,
	ScrollLock: 0x91,
	NumLock: 0x90,
	Insert: 0x2D,
	Delete: 0x2E,
	Home: 0x24,
	End: 0x23,
	PageUp: 0x21,
	PageDown: 0x22,
	ArrowLeft: 0x25,
	ArrowUp: 0x26,
	ArrowRight: 0x27,
	ArrowDown: 0x28,
	NumpadMultiply: 0x6A,
	NumpadAdd: 0x6B,
	NumpadSubtract: 0x6D,
	NumpadDecimal: 0x6E,
	NumpadDivide: 0x6F,
	NumpadEnter: 0x0D,
};

for (let i = 0; i < 26; i++)
	KEY_MAP[`Key${String.fromCharCode(65 + i)}`] = 0x41 + i;

for (let i = 0; i < 10; i++)
	KEY_MAP[`Numpad${i}`] = 0x60 + i;

for (let i = 1; i <= 12; i++)
	KEY_MAP[`F${i}`] = 0x6F + i;

let ws;
let reconnectTimer = 0;
let sessionEnded = false;
let streaming = false;
let currentState = "idle";
let currentHost = "";
let wsConnecting = false;
let promptKey = "";
let hostsSignature = "";
let pollTimer = 0;
let polling = false;
let monitors = [];
let selectedMonitor = 0;
let received = 0;
let rendered = 0;
let dropped = 0;
let bytes = 0;
let lastReport = performance.now();
let decoding = false;
let hostCursorVisible = true;
let cursorMode = "auto";
let viewerMoving = false;
let cursorMoveTimer = 0;
let h264Decoder = null;
let h264Codec = "";
let h264NeedsKeyframe = true;
let h264StatusError = false;
let h264UnsupportedShown = false
let h264LatencySum = 0;
let h264LatencyCount = 0;
let h264LastLatencyLog = 0;

function decodeJpeg(data) {
	return new Promise((resolve, reject) => {
		const url = URL.createObjectURL(new Blob([data], { type: "image/jpeg" }));
		const img = new Image();

		img.onload = () => {
			URL.revokeObjectURL(url);
			resolve(img);
		};

		img.onerror = () => {
			URL.revokeObjectURL(url);
			reject(new Error("JPEG decode failed"));
		};

		img.src = url;
	});
}

function findSps(bytes) {
	for (let i = 0; i + 3 < bytes.length; i++) {
		if (bytes[i] !== 0 || bytes[i + 1] !== 0)
			continue;

		let start = 0;
		if (bytes[i + 2] === 1)
			start = i + 3;
		else if (bytes[i + 2] === 0 && i + 3 < bytes.length && bytes[i + 3] === 1)
			start = i + 4;
		else
			continue;

		if (start + 3 < bytes.length && (bytes[start] & 0x1f) === 7)
			return [bytes[start + 1], bytes[start + 2], bytes[start + 3]];

		i = start - 1;
	}

	return null;
}

function onH264Frame(frame) {
	const now = performance.now();
	const latencyMs = now - frame.timestamp / 1000;
	h264LatencySum += latencyMs;
	h264LatencyCount++;

	if (now - h264LastLatencyLog >= 1000) {
		console.log(`[h264] decode->output latency ${(h264LatencySum / h264LatencyCount).toFixed(1)} ms, queue=${h264Decoder?.decodeQueueSize ?? 0}`);
		h264LastLatencyLog = now;
		h264LatencySum = 0;
		h264LatencyCount = 0;
	}
	
	try {
		if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
			canvas.width = frame.displayWidth;
			canvas.height = frame.displayHeight;
			fitCanvasToStage();
		}

		ctx.drawImage(frame, 0, 0);

		rendered++;
		canvas.classList.add("visible");
		placeholder.classList.add("hidden");

		if (h264StatusError) {
			h264StatusError = false;
			if (currentState === "streaming")
				setStatus("Connected", "ok");
		}

		updateStats();
	} finally {
		frame.close();
	}
}

function resetH264Decoder() {
	if (h264Decoder) {
		try {
			if (h264Decoder.state !== "closed")
				h264Decoder.close();
		} catch {
			// already closed
		}
		h264Decoder = null;
	}

	h264Codec = "";
	h264NeedsKeyframe = true;
}

function configureH264Decoder(codec) {
	if (h264Decoder && h264Codec === codec && h264Decoder.state === "configured")
		return;

	resetH264Decoder();

	const decoder = new VideoDecoder({
		output: onH264Frame,
		error: (err) => {
			console.error("H.264 decoder error", err);
			if (h264Decoder === decoder) {
				resetH264Decoder();
				h264StatusError = true;
				if (currentState === "streaming")
					setStatus("H.264 decoder reset - waiting for keyframe", "warn");
			}
		},
	});

	try {
		decoder.configure({ codec, optimizeForLatency: true });
	} catch (err) {
		try {
			decoder.close();
		} catch {
			// ignore
		}
		throw err;
	}

	h264Decoder = decoder;
	h264Codec = codec;
}


const pressedButtons = new Set();
const pressedKeys = new Map();
let composing = false;
let deadKeyPending = false;
let clipboardCopyPending = false;

let pendingMove = null;
let moveFrame = 0;
let wheelVertical = 0;
let wheelHorizontal = 0;

function setStatus(text, kind) {
	statusEl.textContent = text;
	statusEl.className = "status" + (kind ? " " + kind : "");
	fsStatusEl.textContent = text;
	fsStatusEl.className = "status" + (kind ? " " + kind : "");
}

function isFullscreen() {
	return document.fullscreenElement != null;
}

function fitCanvasToStage() {
	if (!isFullscreen()) {
		canvas.style.width = "";
		canvas.style.height = "";
		return;
	}

	const stageWidth = stage.clientWidth;
	const stageHeight = stage.clientHeight;
	if (stageWidth <= 0 || stageHeight <= 0 || canvas.width <= 0 || canvas.height <= 0)
		return;

	const scale = Math.min(stageWidth / canvas.width, stageHeight / canvas.height);
	canvas.style.width = `${Math.floor(canvas.width * scale)}px`;
	canvas.style.height = `${Math.floor(canvas.height * scale)}px`;
}

async function enterFullscreen() {
	if (isFullscreen())
		return;
	
	try {
		await document.documentElement.requestFullscreen({
			keyboardLock: "browser"
		});
		return;
	} catch (err) {
		console.warn("Fullscreen with keyboardLock option failed", err);
	}

	try {
		await document.documentElement.requestFullscreen();
	} catch (err) {
		console.warn("Fullscreen request failed", err);
		return;
	}

	// Capture Escape and browser shortcuts (Ctrl+W, Ctrl+T, ...) and send them to
	// the Host. Chrome still exits if Escape is held for ~2 seconds; the Exit
	// fullscreen button is always available as well.
	if (navigator.keyboard?.lock) {
		try {
			await navigator.keyboard.lock();
		} catch (err) {
			console.warn("Keyboard lock API unavailable; Escape and browser shortcuts stay local", err);
		}
	}
}

function exitFullscreen() {
	if (!isFullscreen())
		return;

	document.exitFullscreen().catch((err) => console.warn("Exit fullscreen failed", err));
}

function toggleFullscreen() {
	if (isFullscreen())
		exitFullscreen();
	else
		enterFullscreen();
}

fullscreenBtn.addEventListener("click", toggleFullscreen);
const EXIT_DRAG_THRESHOLD = 4;
const EXIT_MIN_WIDTH = 96;
const EXIT_MIN_HEIGHT = 32;

let exitDrag = null;
let exitResize = null;
let exitDragMoved = false;

function clampExitButton() {
	if (!isFullscreen() || !exitFullscreenBtn.style.left)
		return;

	const rect = exitFullscreenBtn.getBoundingClientRect();
	const maxLeft = Math.max(0, window.innerWidth - rect.width);
	const maxTop = Math.max(0, window.innerHeight - rect.height);

	exitFullscreenBtn.style.left = `${Math.min(Math.max(0, rect.left), maxLeft)}px`;
	exitFullscreenBtn.style.top = `${Math.min(Math.max(0, rect.top), maxTop)}px`;
	exitFullscreenBtn.style.right = "auto";
}

exitFullscreenBtn.addEventListener("click", (event) => {
	if (exitDragMoved) {
		exitDragMoved = false;
		event.preventDefault();
		return;
	}

	exitFullscreen();
});

exitFullscreenBtn.addEventListener("pointerdown", (event) => {
	if (event.target === exitFullscreenResizeEl || event.button !== 0 || !isFullscreen())
		return;

	const rect = exitFullscreenBtn.getBoundingClientRect();

	exitDrag = {
		pointerId: event.pointerId,
		startX: event.clientX,
		startY: event.clientY,
		startLeft: rect.left,
		startTop: rect.top,
		moved: false,
	};
	exitDragMoved = false;
	exitFullscreenBtn.classList.add("dragging");

	try {
		exitFullscreenBtn.setPointerCapture(event.pointerId);
	} catch {
		// pointer capture is best-effort
	}
});

exitFullscreenResizeEl.addEventListener("pointerdown", (event) => {
	if (event.button !== 0 || !isFullscreen())
		return;

	event.preventDefault();
	event.stopPropagation();
	exitDragMoved = true;

	const rect = exitFullscreenBtn.getBoundingClientRect();

	exitResize = {
		pointerId: event.pointerId,
		startX: event.clientX,
		startY: event.clientY,
		startWidth: rect.width,
		startHeight: rect.height,
		left: rect.left,
		top: rect.top,
	};

	try {
		exitFullscreenResizeEl.setPointerCapture(event.pointerId);
	} catch {
		// pointer capture is best-effort
	}
});

window.addEventListener("pointermove", (event) => {
	if (exitResize && event.pointerId === exitResize.pointerId) {
		const maxWidth = Math.max(EXIT_MIN_WIDTH, window.innerWidth - exitResize.left);
		const maxHeight = Math.max(EXIT_MIN_HEIGHT, window.innerHeight - exitResize.top);
		const width = Math.min(maxWidth, Math.max(EXIT_MIN_WIDTH, exitResize.startWidth + event.clientX - exitResize.startX));
		const height = Math.min(maxHeight, Math.max(EXIT_MIN_HEIGHT, exitResize.startHeight + event.clientY - exitResize.startY));

		exitFullscreenBtn.style.width = `${width}px`;
		exitFullscreenBtn.style.height = `${height}px`;
		exitFullscreenBtn.style.fontSize = `${Math.max(11, Math.min(32, height * 0.38))}px`;
		return;
	}

	if (!exitDrag || event.pointerId !== exitDrag.pointerId)
		return;

	const dx = event.clientX - exitDrag.startX;
	const dy = event.clientY - exitDrag.startY;

	if (!exitDrag.moved && Math.hypot(dx, dy) < EXIT_DRAG_THRESHOLD)
		return;

	exitDrag.moved = true;
	exitDragMoved = true;

	const rect = exitFullscreenBtn.getBoundingClientRect();
	const maxLeft = Math.max(0, window.innerWidth - rect.width);
	const maxTop = Math.max(0, window.innerHeight - rect.height);
	const left = Math.min(maxLeft, Math.max(0, exitDrag.startLeft + dx));
	const top = Math.min(maxTop, Math.max(0, exitDrag.startTop + dy));

	exitFullscreenBtn.style.left = `${left}px`;
	exitFullscreenBtn.style.top = `${top}px`;
	exitFullscreenBtn.style.right = "auto";
});

function endExitPointer(event) {
	if (exitResize && event.pointerId === exitResize.pointerId) {
		exitResize = null;
		return;
	}

	if (exitDrag && event.pointerId === exitDrag.pointerId) {
		exitDrag = null;
		exitFullscreenBtn.classList.remove("dragging");
	}
}

window.addEventListener("pointerup", endExitPointer);
window.addEventListener("pointercancel", endExitPointer);

document.addEventListener("fullscreenchange", () => {
	const active = isFullscreen();
	document.body.classList.toggle("is-fullscreen", active);

	if (active) {
		fitCanvasToStage();
		clampExitButton();
		keyboardSink.focus({ preventScroll: true });
		return;
	}

	exitDrag = null;
	exitResize = null;
	exitFullscreenBtn.classList.remove("dragging");
	navigator.keyboard?.unlock?.();
	canvas.style.width = "";
	canvas.style.height = "";
	releaseAllInputs();
});

window.addEventListener("resize", () => {
	fitCanvasToStage();
	clampExitButton();
});

function hasActiveSession() {
	return streaming && !sessionEnded && ws?.readyState === WebSocket.OPEN;
}

function updateLocalCursor() {
	let visible;

	if (!hasActiveSession())
		visible = true; // disconnected/connecting/reconnecting/ended: never hide the local cursor
	else if (cursorMode === "both")
		visible = true;
	else if (cursorMode === "host")
		visible = false;
	else
		visible = viewerMoving || !hostCursorVisible;

	canvas.classList.toggle("show-local-cursor", visible);
	document.body.classList.toggle("local-cursor", visible);
}

function markViewerMoving() {
	if (cursorMode !== "auto")
		return;

	viewerMoving = true;
	updateLocalCursor();

	clearTimeout(cursorMoveTimer);
	cursorMoveTimer = setTimeout(() => {
		viewerMoving = false;
		cursorMoveTimer = 0;
		updateLocalCursor();
	}, CURSOR_MOVE_MS);
}

function sendCursorMode() {
	sendControl({ type: "cursor", suppressWhileMoving: cursorMode === "auto" });
}

function setCursorMode(mode) {
	if (mode !== "auto" && mode !== "both" && mode !== "host")
		mode = "auto";

	cursorMode = mode;

	if (mode !== "auto") {
		clearTimeout(cursorMoveTimer);
		cursorMoveTimer = 0;
		viewerMoving = false;
	}

	try {
		localStorage.setItem("deskLink.cursorMode", mode);
	} catch {
		// storage can be unavailable
	}

	updateLocalCursor();
	sendCursorMode();
}

function updateStats() {
	const now = performance.now();
	if (now - lastReport < 1000) return;

	const dt = now - lastReport;
	statsEl.textContent = `${Math.round(rendered * 1000 / dt)} fps rendered · ${Math.round(received * 1000 / dt)} received · ${dropped} dropped · ${Math.round(bytes / 1024)} KB/s`;
	received = 0;
	rendered = 0;
	dropped = 0;
	bytes = 0;
	lastReport = now;
}

async function handleClipboardMessage(msg) {
	if (msg.status !== "ok" || typeof msg.text !== "string" || msg.text.length === 0) {
		if (msg.status !== "unchanged")
			console.warn(`Clipboard copy failed: ${msg.status}`);
		return;
	}

	if (!navigator.clipboard?.writeText) {
		console.warn("Local clipboard write is not supported by this browser.");
		return;
	}

	try {
		await navigator.clipboard.writeText(msg.text);
	} catch (err) {
		console.warn("Could not write to the local clipboard.", err);
	}
}

function handleControlMessage(text) {
	let msg;
	try {
		msg = JSON.parse(text);
	} catch {
		return;
	}
	
	if (msg.type === "session") {
		streaming = msg.state === "streaming";
		updateLocalCursor();
		
		if (msg.state === "ended") {
			sessionEnded = true;
			
			if (reconnectTimer) {
				clearTimeout(reconnectTimer);
				reconnectTimer = 0;
			}
			
			monitorEl.disabled = true;
			releaseAllInputs();
			setStatus(msg.reason ? `Session ended - ${msg.reason}` : "Session ended", "err");
			return;
		}
		
		sessionEnded = false;
		
		if (msg.state === "streaming") {
			setStatus("Connected", "ok");
			sendCursorMode();
		} else if (msg.state === "reconnecting") {
			monitorEl.disabled = true;
			const attempt = msg.attempt ? ` (attempt ${msg.attempt})` : "";
			setStatus(msg.reason ? `Reconnecting - ${msg.reason}${attempt}` : `Reconnecting...${attempt}`, "warn");
		} else {
			monitorEl.disabled = true;
			setStatus("Connecting...", "warn");
		}
		
		return;
	}

	if (msg.type === "clipboard") {
		clipboardCopyPending = false;
		handleClipboardMessage(msg);
		return;
	}
	
	if (msg.type !== "monitors") return;

	monitors = Array.isArray(msg.monitors) ? msg.monitors : [];
	monitorEl.innerHTML = "";

	for (const monitor of monitors) {
		const option = document.createElement("option");
		option.value = monitor.index;
		option.textContent =
			`Monitor ${monitor.index + 1} · ${monitor.width}×${monitor.height}` +
			(monitor.isPrimary ? " · primary" : "");
		monitorEl.appendChild(option);
	}

	selectedMonitor = msg.selected ?? monitors[0]?.index ?? 0;
	monitorEl.value = String(selectedMonitor);
	monitorEl.disabled = monitors.length === 0;
}

function sendControl(message) {
	if (ws?.readyState !== WebSocket.OPEN)
		return false;

	ws.send(JSON.stringify(message));
	return true;
}

function isKeyboardFocused() {
	return document.activeElement === keyboardSink;
}

function getMonitorPoint(event) {
	const rect = canvas.getBoundingClientRect();
	if (rect.width <= 0 || rect.height <= 0)
		return null;

	const x = Math.floor((event.clientX - rect.left) * canvas.width / rect.width);
	const y = Math.floor((event.clientY - rect.top) * canvas.height / rect.height);

	return {
		x: Math.max(0, Math.min(canvas.width - 1, x)),
		y: Math.max(0, Math.min(canvas.height - 1, y)),
	};
}

function flushMove() {
	if (moveFrame) {
		cancelAnimationFrame(moveFrame);
		moveFrame = 0;
	}

	if (!pendingMove)
		return;

	const point = pendingMove;
	pendingMove = null;
	sendControl({ type: "move", x: point.x, y: point.y });
}

function queueMove(event) {
	const point = getMonitorPoint(event);
	if (!point)
		return;

	pendingMove = point;
	if (!moveFrame)
		moveFrame = requestAnimationFrame(flushMove);
}

function sendMoveNow(event) {
	const point = getMonitorPoint(event);
	if (!point)
		return;

	pendingMove = point;
	flushMove();
}

// browser MouseEvent.button -> protocol: 0 left, 1 right, 2 middle, 3 X1, 4 X2
function mapButton(button) {
	switch (button) {
		case 0: return 0;
		case 2: return 1;
		case 1: return 2;
		case 3: return 3;
		case 4: return 4;
		default: return -1;
	}
}

function releaseButton(button) {
	if (!pressedButtons.has(button))
		return;

	pressedButtons.delete(button);
	sendControl({ type: "button", button, down: false });
}

function releaseAllButtons() {
	if(!sessionEnded)
		for (const button of pressedButtons)
			sendControl({ type: "button", button, down: false });
	pressedButtons.clear();
}

function releaseAllKeys() {
	if(!sessionEnded)
		for (const key of pressedKeys.values())
			sendControl({ type: "key", key, down: false });
	pressedKeys.clear();
}

function releaseAllInputs() {
	if (moveFrame) {
		cancelAnimationFrame(moveFrame);
		moveFrame = 0;
	}

	pendingMove = null;
	wheelVertical = 0;
	wheelHorizontal = 0;
	composing = false;
	deadKeyPending = false;
	keyboardSink.value = "";

	releaseAllButtons();
	releaseAllKeys();
}

function accumulateWheel(notches, horizontal) {
	let accumulator = horizontal ? wheelHorizontal : wheelVertical;
	accumulator += notches;

	const whole = Math.trunc(accumulator);
	if (whole !== 0) {
		accumulator -= whole;
		sendControl({
			type: "wheel",
			delta: whole * WHEEL_DELTA,
			horizontal,
		});
	}

	if (horizontal)
		wheelHorizontal = accumulator;
	else
		wheelVertical = accumulator;
}

canvas.addEventListener("pointermove", (event) => {
	markViewerMoving();
	queueMove(event);
});

canvas.addEventListener("pointerdown", (event) => {
	keyboardSink.focus({ preventScroll: true });
	event.preventDefault();
	markViewerMoving();

	const button = mapButton(event.button);
	if (button < 0)
		return;

	try {
		canvas.setPointerCapture(event.pointerId);
	} catch {
		// pointer capture is best-effort
	}

	sendMoveNow(event);

	if (pressedButtons.has(button))
		return;

	pressedButtons.add(button);
	sendControl({ type: "button", button, down: true });
});

canvas.addEventListener("pointerup", (event) => {
	const button = mapButton(event.button);
	if (button >= 0)
		releaseButton(button);
});

canvas.addEventListener("pointercancel", releaseAllButtons);

canvas.addEventListener("lostpointercapture", releaseAllButtons);

canvas.addEventListener("contextmenu", (event) => {
	event.preventDefault();
});

function handleWheel(event) {
	event.preventDefault();

	if (event.deltaX === 0 && event.deltaY === 0)
		return;

	sendMoveNow(event);
	markViewerMoving();

	const scale = event.deltaMode === 1 ? 1 / 3 : event.deltaMode === 2 ? 3 : 1 / 100;
	accumulateWheel(-event.deltaY * scale, false);
	accumulateWheel(event.deltaX * scale, true);
}

canvas.addEventListener("wheel", handleWheel, { passive: false });

// In fullscreen the canvas is letterboxed; clicks, moves and wheel events on the
// black bars still focus the keyboard sink or reach the Host (clamped to edges).
stage.addEventListener("pointerdown", (event) => {
	if (event.target !== stage || !isFullscreen())
		return;

	event.preventDefault();
	keyboardSink.focus({ preventScroll: true });
});

stage.addEventListener("pointermove", (event) => {
	if (event.target !== stage || !isFullscreen())
		return;

	markViewerMoving();
	queueMove(event);
});

stage.addEventListener("wheel", (event) => {
	if (event.target !== stage || !isFullscreen())
		return;

	handleWheel(event);
}, { passive: false });

document.addEventListener("contextmenu", (event) => {
	if (isFullscreen())
		event.preventDefault();
});

keyboardSink.addEventListener("focus", () => {
	keyboardSink.value = "";
	composing = false;
	deadKeyPending = false;
	canvas.classList.add("focused");
});

keyboardSink.addEventListener("blur", () => {
	canvas.classList.remove("focused");
	releaseAllInputs();
});

window.addEventListener("blur", releaseAllInputs);

document.addEventListener("visibilitychange", () => {
	if (document.hidden)
		releaseAllInputs();
});

keyboardSink.addEventListener("compositionstart", () => {
	composing = true;
});

keyboardSink.addEventListener("compositionend", (event) => {
	composing = false;
	deadKeyPending = false;

	const text = event.data || keyboardSink.value;
	keyboardSink.value = "";

	if (text)
		sendControl({ type: "text", text });
});

keyboardSink.addEventListener("input", (event) => {
	deadKeyPending = false;

	if (composing || event.isComposing)
		return;

	const text = keyboardSink.value;
	keyboardSink.value = "";

	if (text)
		sendControl({ type: "text", text });
});

keyboardSink.addEventListener("paste", (event) => {
	event.preventDefault();

	if (!hasActiveSession())
		return;

	const text = event.clipboardData?.getData("text/plain") ?? "";
	if (!text)
		return;

	if (new TextEncoder().encode(text).length > CLIPBOARD_MAX_BYTES) {
		console.warn("Clipboard text is too large to send to the Host.");
		return;
	}

	keyboardSink.value = "";
	sendControl({ type: "clipboard-paste", text });
});

window.addEventListener("keydown", (event) => {
	if (!isKeyboardFocused() || event.isComposing || composing)
		return;

	if (event.key === "Dead") {
		deadKeyPending = true;
		// let the browser start dead-key composition in the hidden textarea
		return;
	}

	if (event.key === "Process" || event.key === "AltGraph")
		return;

	if (event.ctrlKey && !event.altKey && !event.shiftKey && !event.metaKey) {
		const key = event.key.toLowerCase();
		const isCopy = key === "c" || event.code === "KeyC";
		const isPaste = key === "v" || event.code === "KeyV";

		if (isCopy || isPaste) {
			deadKeyPending = false;
			
			if (event.repeat) {
				event.preventDefault();
				return;
			}

			if (isCopy) {
				event.preventDefault();

				if (!clipboardCopyPending &&
					hasActiveSession() &&
					sendControl({ type: "clipboard-copy" }))
					clipboardCopyPending = true;
			} else if (!hasActiveSession()) {
				event.preventDefault();
			}

			// For Ctrl+V with an active session, do not preventDefault so the
			// browser fires a paste event on keyboardSink.
			return;
		}
	}

	const altGraph = event.getModifierState("AltGraph");
	const shortcut = (event.ctrlKey || event.altKey || event.metaKey) && !altGraph;
	const singleCharacter = Array.from(event.key).length === 1;

	// Printable characters go through the textarea so the browser applies layout,
	// dead keys, AltGr, and IME. Space still uses VK_SPACE unless a dead key is
	// pending, in which case the browser needs it to finish the composition.
	if (!shortcut && singleCharacter) {
		if (event.code !== "Space" || deadKeyPending)
			return;
	}

	let virtualKey = KEY_MAP[event.code] ?? 0;

	if (shortcut) {
		const logical = vkFromKey(event.key);
		if (logical)
			virtualKey = logical;
	}

	if (!virtualKey)
		return;

	event.preventDefault();
	deadKeyPending = false;

	pressedKeys.set(event.code, virtualKey);
	sendControl({ type: "key", key: virtualKey, down: true });
});

window.addEventListener("keyup", (event) => {
	const virtualKey = pressedKeys.get(event.code);
	if (virtualKey === undefined)
		return;

	event.preventDefault();
	pressedKeys.delete(event.code);
	sendControl({ type: "key", key: virtualKey, down: false });
});

document.addEventListener("visibilitychange", () => {
	if (document.hidden)
		releaseAllInputs();
});

// logical character -> US virtual key, used for Ctrl/Alt/Meta shortcuts
const CHAR_VK = {
	" ": 0x20,
	"-": 0xBD, "_": 0xBD,
	"=": 0xBB, "+": 0xBB,
	"[": 0xDB, "{": 0xDB,
	"]": 0xDD, "}": 0xDD,
	"\\": 0xDC, "|": 0xDC,
	";": 0xBA, ":": 0xBA,
	"'": 0xDE, "\"": 0xDE,
	"`": 0xC0, "~": 0xC0,
	",": 0xBC, "<": 0xBC,
	".": 0xBE, ">": 0xBE,
	"/": 0xBF, "?": 0xBF,
};

function vkFromKey(key) {
	if (key.length === 1) {
		const upper = key.toUpperCase();

		if (upper >= "A" && upper <= "Z")
			return 0x41 + upper.charCodeAt(0) - 65;

		if (key >= "0" && key <= "9")
			return 0x30 + key.charCodeAt(0) - 48;
	}

	return CHAR_VK[key] ?? 0;
}

function closeStreamSocket() {
	if (reconnectTimer) {
		clearTimeout(reconnectTimer);
		reconnectTimer = 0;
	}

	if (ws) {
		ws.onclose = null;
		try {
			ws.close();
		} catch {
			// already closed
		}
		ws = undefined;
		clipboardCopyPending = false;
	}

	wsConnecting = false;
	streaming = false;
	resetH264Decoder();
	h264StatusError = false;
	h264UnsupportedShown = false;
	updateLocalCursor();
}

function connect() {
	if (ws || wsConnecting || sessionEnded)
		return;

	if (currentState !== "streaming" && currentState !== "reconnecting")
		return;

	wsConnecting = true;
	streaming = false;
	resetH264Decoder();
	h264StatusError = false;
	h264UnsupportedShown = false;
	updateLocalCursor();
	setStatus("Connecting...", "warn");
	monitorEl.disabled = true;

	ws = new WebSocket(`ws://${location.host}/ws`);
	ws.binaryType = "arraybuffer";

	ws.onopen = () => {
		wsConnecting = false;
	};

	ws.onclose = () => {
		ws = undefined;
		clipboardCopyPending = false;
		wsConnecting = false;
		streaming = false;
		resetH264Decoder();
		h264StatusError = false;
		monitorEl.disabled = true;
		releaseAllInputs();
		updateLocalCursor();

		if (sessionEnded)
			return;

		if (currentState === "streaming" || currentState === "reconnecting" || currentState === "connecting") {
			if (reconnectTimer)
				clearTimeout(reconnectTimer);
			reconnectTimer = setTimeout(connect, 1500);
		}
	};

	ws.onmessage = async (event) => {
		if (typeof event.data === "string") {
			handleControlMessage(event.data);
			return;
		}

		received++;
		bytes += event.data.byteLength;
		updateStats();

		const packet = new Uint8Array(event.data);
		if (packet.length < 2) {
			dropped++;
			updateStats();
			return;
		}

		const flags = packet[0];
		const codec = packet[1];
		const payload = packet.subarray(2);
		const keyframe = (flags & 2) !== 0;

		if (codec === 2) {
			hostCursorVisible = (flags & 1) !== 0;
			updateLocalCursor();

			if (typeof VideoDecoder === "undefined" || typeof EncodedVideoChunk === "undefined") {
				if (!h264UnsupportedShown) {
					h264UnsupportedShown = true;
					setStatus("H.264 stream needs Chrome/Edge with WebCodecs", "err");
				}
				dropped++;
				updateStats();
				return;
			}

			if (!keyframe && h264NeedsKeyframe) {
				dropped++;
				updateStats();
				return;
			}

			if (keyframe) {
				const sps = findSps(payload);
				if (!sps) {
					console.warn("Dropping H.264 keyframe without SPS");
					h264NeedsKeyframe = true;
					dropped++;
					updateStats();
					return;
				}

				const codecString = "avc1." +
					sps.map((b) => b.toString(16).padStart(2, "0")).join("").toUpperCase();

				try {
					configureH264Decoder(codecString);
				} catch (err) {
					console.error("Failed to configure H.264 decoder", err);
					resetH264Decoder();
					h264StatusError = true;
					if (currentState === "streaming")
						setStatus("H.264 decoder unavailable", "err");
					dropped++;
					updateStats();
					return;
				}

				h264NeedsKeyframe = false;
			}

			if (!h264Decoder || h264Decoder.state !== "configured") {
				h264NeedsKeyframe = true;
				dropped++;
				updateStats();
				return;
			}

			try {
				h264Decoder.decode(new EncodedVideoChunk({
					type: keyframe ? "key" : "delta",
					timestamp: Math.round(performance.now() * 1000),
					data: payload,
				}));
			} catch (err) {
				console.error("H.264 decode call failed", err);
				resetH264Decoder();
				h264StatusError = true;
				if (currentState === "streaming")
					setStatus("H.264 decoder reset - waiting for keyframe", "warn");
				dropped++;
			}

			updateStats();
			return;
		}

		if (codec !== 1) {
			dropped++;
			updateStats();
			return;
		}

		if (decoding) {
			dropped++;
			updateStats();
			return;
		}
		decoding = true;

		try {
			const img = await decodeJpeg(payload);

			if (canvas.width !== img.naturalWidth || canvas.height !== img.naturalHeight) {
				canvas.width = img.naturalWidth;
				canvas.height = img.naturalHeight;
				fitCanvasToStage();
			}

			ctx.drawImage(img, 0, 0);

			hostCursorVisible = (flags & 1) !== 0;
			updateLocalCursor();

			rendered++;
			canvas.classList.add("visible");
			placeholder.classList.add("hidden");
		} catch (err) {
			console.error("Failed to decode frame", err);
		} finally {
			decoding = false;
			updateStats();
		}
	};
}

monitorEl.addEventListener("change", () => {
	if (ws?.readyState !== WebSocket.OPEN) return;

	releaseAllInputs();
	resetH264Decoder();
	selectedMonitor = Number(monitorEl.value);
	sendControl({ type: "select", monitor: selectedMonitor });
});

const savedCursorMode = localStorage.getItem("deskLink.cursorMode");
if (savedCursorMode === "auto" || savedCursorMode === "both" || savedCursorMode === "host")
	cursorModeEl.value = savedCursorMode;

setCursorMode(cursorModeEl.value);

cursorModeEl.addEventListener("change", () => {
	setCursorMode(cursorModeEl.value);
});

function showPrompt(session) {
	if (session.state !== "awaiting-pin" && session.state !== "awaiting-fingerprint") {
		promptPanel.classList.add("hidden");
		promptKey = "";
		return;
	}

	const host = session.host || "";
	const reason = session.reason || "";
	const fingerprint = session.fingerprint || "";
	const key = `${session.state}|${host}|${reason}|${fingerprint}`;
	const changed = key !== promptKey;
	promptKey = key;

	promptPanel.classList.remove("hidden");

	if (session.state === "awaiting-fingerprint") {
		promptText.textContent = `Confirm the fingerprint shown on ${host}:`;
		fingerprintPrompt.classList.remove("hidden");
		pinPromptForm.classList.add("hidden");
		fingerprintValue.textContent = fingerprint;
		return;
	}

	fingerprintPrompt.classList.add("hidden");
	pinPromptForm.classList.remove("hidden");
	promptText.textContent = reason
		? `Enter the PIN for ${host} (${reason})`
		: "Enter the PIN shown on host";

	if (changed) {
		pinInput.value = "";
		pinInput.focus();
	}
}

function setPickerMessage(text, isError) {
	pickerMessage.textContent = text || "";
	pickerMessage.classList.toggle("err", Boolean(isError));
}

function applySession(session) {
	if (!session || typeof session !== "object")
		return;

	currentState = session.state || "idle";
	currentHost = session.host || "";

	if (currentHost) {
		try {
			localStorage.setItem("deskLink.lastHost", currentHost);
		} catch {
			// storage can be unavailable
		}
	}

	const streamView = currentState === "streaming" || currentState === "reconnecting";
	document.body.classList.toggle("mode-stream", streamView);
	document.body.classList.toggle("mode-picker", !streamView);

	if (streamView) {
		sessionEnded = false;
		promptPanel.classList.add("hidden");
		promptKey = "";

		if (currentState === "streaming") {
			setStatus("Connected", "ok");
		} else {
			const attempt = session.attempt ? ` (attempt ${session.attempt})` : "";
			setStatus(
				session.reason
					? `Reconnecting - ${session.reason}${attempt}`
					: `Reconnecting...${attempt}`,
				"warn"
			);
		}

		connect();
		return;
	}

	closeStreamSocket();

	if (isFullscreen())
		exitFullscreen();

	canvas.classList.remove("visible");
	placeholder.classList.remove("hidden");

	if (currentState === "ended") {
		sessionEnded = true;
		setPickerMessage(session.reason || "Session ended.", true);
		showPrompt(session);
		return;
	}

	if (currentState === "idle") {
		setPickerMessage("", false);
		showPrompt(session);
		return;
	}

	if (currentState === "connecting") {
		setPickerMessage("Connecting to host...", false);
		showPrompt(session);
		return;
	}

	showPrompt(session);
}

function renderHosts(hosts) {
	const list = Array.isArray(hosts) ? hosts : [];
	const signature = JSON.stringify(
		list.map((host) => [host.address, host.hostName, Boolean(host.pinned)])
	);

	if (signature === hostsSignature)
		return;

	hostsSignature = signature;
	hostsEl.innerHTML = "";

	if (list.length === 0) {
		const empty = document.createElement("p");
		empty.className = "host-empty";
		empty.textContent = "Looking for Hosts... Make sure the Host is running on this network.";
		hostsEl.appendChild(empty);
		return;
	}

	for (const host of list) {
		const row = document.createElement("button");
		row.type = "button";
		row.className = "host-row";

		const name = document.createElement("span");
		name.className = "host-name";
		name.textContent = host.hostName || host.address;
		row.appendChild(name);

		const address = document.createElement("span");
		address.className = "host-address";
		address.textContent = `${host.address}:${host.port}`;
		row.appendChild(address);

		if (host.pinned) {
			const badge = document.createElement("span");
			badge.className = "badge";
			badge.textContent = "trusted";
			row.appendChild(badge);
		}

		row.addEventListener("click", () => startConnect(host.address));
		hostsEl.appendChild(row);
	}
}

async function startConnect(host) {
	const target = (host || "").trim();

	if (!target) {
		setPickerMessage("Enter a Host address.", true);
		return;
	}

	try {
		localStorage.setItem("deskLink.lastHost", target);
	} catch {
		// storage can be unavailable
	}

	setPickerMessage(`Connecting to ${target}...`, false);

	try {
		const response = await fetch("/api/session/connect", {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ host: target }),
		});

		if (!response.ok) {
			let message = "Could not connect.";

			try {
				const body = await response.json();
				if (body?.error)
					message = body.error;
			} catch {
				// response was not JSON
			}

			setPickerMessage(message, true);
			return;
		}

		pollSoon();
	} catch {
		setPickerMessage("Could not reach the Viewer backend.", true);
	}
}

async function poll() {
	if (polling)
		return;

	polling = true;

	try {
		const response = await fetch("/api/session", { cache: "no-store" });

		if (response.ok) {
			const session = await response.json();
			applySession(session);
		}

		if (document.body.classList.contains("mode-picker")) {
			const discoveryResponse = await fetch("/api/discovery", { cache: "no-store" });

			if (discoveryResponse.ok) {
				const body = await discoveryResponse.json();
				renderHosts(body?.hosts);
			}
		}
	} catch {
		// transient failures are retried on the next tick
	} finally {
		polling = false;

		if (pollTimer)
			clearTimeout(pollTimer);

		pollTimer = setTimeout(poll, 200);
	}
}

function pollSoon() {
	if (pollTimer) {
		clearTimeout(pollTimer);
		pollTimer = 0;
	}

	poll();
}

async function submitFingerprint(accept) {
	try {
		await fetch("/api/session/fingerprint", {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ accept: Boolean(accept) }),
		});
	} catch {
		// poll below reflects the outcome
	}

	pollSoon();
}

manualConnectForm.addEventListener("submit", (event) => {
	event.preventDefault();
	startConnect(manualHostInput.value);
});

fingerprintAcceptBtn.addEventListener("click", () => submitFingerprint(true));
fingerprintRejectBtn.addEventListener("click", () => submitFingerprint(false));

pinPromptForm.addEventListener("submit", async (event) => {
	event.preventDefault();

	const pin = pinInput.value.trim();
	if (!pin)
		return;

	try {
		await fetch("/api/session/pin", {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ pin }),
		});
	} catch {
		// poll below reflects the outcome
	}

	pinInput.value = "";
	pollSoon();
});

changeHostBtn.addEventListener("click", async () => {
	closeStreamSocket();
	sessionEnded = false;

	try {
		await fetch("/api/session/disconnect", { method: "POST" });
	} catch {
		// poll below reflects the outcome
	}

	pollSoon();
});

try {
	const lastHost = localStorage.getItem("deskLink.lastHost");
	if (lastHost)
		manualHostInput.value = lastHost;
} catch {
	// storage can be unavailable
}

poll();
