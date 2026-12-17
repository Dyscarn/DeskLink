const canvas = document.getElementById("screen");
const ctx = canvas.getContext("2d");
const statusEl = document.getElementById("status");
const statsEl = document.getElementById("stats");
const placeholder = document.getElementById("placeholder");
const monitorEl = document.getElementById("monitor");

let ws;
let received = 0;
let rendered = 0;
let dropped = 0;
let bytes = 0;
let lastReport = performance.now();
let rendering = false;

function setStatus(text, kind) {
	statusEl.textContent = text;
	statusEl.className = "status" + (kind ? " " + kind : "");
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

function handleControlMessage(text) {
	let msg;
	try {
		msg = JSON.parse(text);
	} catch {
		return;
	}

	if (msg.type !== "monitors") return;

	const monitors = Array.isArray(msg.monitors) ? msg.monitors : [];
	monitorEl.innerHTML = "";

	for (const monitor of monitors) {
		const option = document.createElement("option");
		option.value = monitor.index;
		option.textContent =
			`Monitor ${monitor.index + 1} · ${monitor.width}×${monitor.height}` +
			(monitor.isPrimary ? " · primary" : "");
		monitorEl.appendChild(option);
	}

	const selected = msg.selected ?? monitors[0]?.index ?? 0;
	monitorEl.value = String(selected);
	monitorEl.disabled = monitors.length === 0;
}

function connect() {
	setStatus("Connecting...");
	monitorEl.disabled = true;

	ws = new WebSocket(`ws://${location.host}/ws`);
	ws.binaryType = "arraybuffer";

	ws.onopen = () => setStatus("Connected", "ok");

	ws.onclose = () => {
		setStatus("Disconnected — retrying...", "err");
		monitorEl.disabled = true;
		setTimeout(connect, 1500);
	};

	ws.onmessage = async (event) => {
		if (typeof event.data === "string") {
			handleControlMessage(event.data);
			return;
		}

		received++;
		bytes += event.data.byteLength;
		updateStats();

		if (rendering) {
			dropped++;
			updateStats();
			return;
		} // drop this frame if previous one is still decoding
		rendering = true;

		try {
			const blob = new Blob([event.data], { type: "image/jpeg" });
			const bitmap = await createImageBitmap(blob);

			if (canvas.width !== bitmap.width || canvas.height !== bitmap.height) {
				canvas.width = bitmap.width;
				canvas.height = bitmap.height;
			}

			ctx.drawImage(bitmap, 0, 0);
			bitmap.close();

			rendered++;
			canvas.classList.add("visible");
			placeholder.classList.add("hidden");
		} catch (err) {
			console.error("Failed to decode frame", err);
		} finally {
			rendering = false;
			updateStats();
		}
	};
}

monitorEl.addEventListener("change", () => {
	if (ws?.readyState !== WebSocket.OPEN) return;
	ws.send(JSON.stringify({ type: "select", monitor: Number(monitorEl.value) }));
});

connect();