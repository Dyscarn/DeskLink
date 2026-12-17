const canvas = document.getElementById("screen");
const ctx = canvas.getContext("2d");
const statusEl = document.getElementById("status");
const statsEl = document.getElementById("stats");
const placeholder = document.getElementById("placeholder");

let ws;
let frames = 0;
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

	const fps = Math.round(frames * 1000 / (now - lastReport));
	statsEl.textContent = `${fps} fps · ${Math.round(bytes / 1024)} KB/s`;
	frames = 0;
	bytes = 0;
	lastReport = now;
}

function connect() {
	setStatus("Connecting...");

	ws = new WebSocket(`ws://${location.host}/ws`);
	ws.binaryType = "arraybuffer";

	ws.onopen = () => setStatus("Connected", "ok");

	ws.onclose = () => {
		setStatus("Disconnected — retrying...", "err");
		setTimeout(connect, 1500);
	};

	ws.onmessage = async (event) => {
		frames++;
		bytes += event.data.byteLength;
		updateStats();

		if (rendering) return; // drop this frame if previous one is still decoding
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

			canvas.classList.add("visible");
			placeholder.classList.add("hidden");
		} catch (err) {
			console.error("Failed to decode frame", err);
		} finally {
			rendering = false;
		}
	};
}

connect();