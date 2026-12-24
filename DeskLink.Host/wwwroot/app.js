const statusEl = document.getElementById("status");
const sessionTimeEl = document.getElementById("session-time");
const pinEl = document.getElementById("pin");
const fingerprintEl = document.getElementById("fingerprint");
const listenAddressEl = document.getElementById("listen-address");
const reachableEl = document.getElementById("reachable");
const viewerEl = document.getElementById("viewer");
const monitorsEl = document.getElementById("monitors");
const selectedMonitorEl = document.getElementById("selected-monitor");
const fpsEl = document.getElementById("fps");
const targetFpsEl = document.getElementById("target-fps");
const qualityEl = document.getElementById("quality");
const bitrateEl = document.getElementById("bitrate");
const skippedEl = document.getElementById("skipped");
const sessionCountEl = document.getElementById("session-count");
const eventsEl = document.getElementById("events");
const errorCard = document.getElementById("error-card");
const errorEl = document.getElementById("error");
const codecSelect = document.getElementById("codec");
const setupCard = document.getElementById("setup-card");
const networkSelect = document.getElementById("network-select");
const startListeningBtn = document.getElementById("start-listening");
const streamCodecEl = document.getElementById("stream-codec");
const stopListeningBtn = document.getElementById("stop-listening");

const REFRESH_MS = 1000;

const STATE_LABELS = {
	starting: "Starting...",
	waiting: "Waiting for viewer",
	authenticating: "Authenticating...",
	streaming: "Streaming",
	stopped: "Stopped",
	setup: "Choose a network",
	stopping: "Stopping...",
};

const STATE_KINDS = {
	streaming: "ok",
	authenticating: "warn",
	stopped: "err",
};

let codecRequestInFlight = false;
let networkSignature = "";

function setStatus(text, kind) {
	statusEl.textContent = text;
	statusEl.className = "status" + (kind ? " " + kind : "");
}

function formatDuration(startedAt) {
	if (!startedAt)
		return "";

	const seconds = Math.max(0, Math.floor((Date.now() - new Date(startedAt).getTime()) / 1000));
	const hours = Math.floor(seconds / 3600);
	const minutes = Math.floor((seconds % 3600) / 60);
	const secs = seconds % 60;

	if (hours > 0)
		return `Connected ${hours}h ${minutes}m`;

	if (minutes > 0)
		return `Connected ${minutes}m ${secs}s`;

	return `Connected ${secs}s`;
}

function formatBitrate(bytesPerSecond) {
	if (!bytesPerSecond || bytesPerSecond <= 0)
		return "-";

	const kbps = bytesPerSecond * 8 / 1000;

	if (kbps >= 1000)
		return `${(kbps / 1000).toFixed(1)} Mbps`;

	return `${Math.round(kbps)} kbps`;
}

function renderEvents(events) {
	eventsEl.textContent = "";

	if (!Array.isArray(events))
		return;

	// newest first
	for (const event of [...events].reverse()) {
		const item = document.createElement("li");
		item.className = `event ${event.kind ?? "info"}`;

		const time = event.at ? new Date(event.at).toLocaleTimeString() : "";
		const message = event.message ?? "";

		item.textContent = time ? `${time}  ${message}` : message;
		eventsEl.appendChild(item);
	}
}

function formatCodec(codec) {
	return codec === "h264" ? "H.264" : codec === "jpeg" ? "JPEG" : "-";
}

function populateNetworks(candidates) {
	const list = Array.isArray(candidates) ? candidates : [];
	const signature = JSON.stringify(list);

	if (signature === networkSignature)
		return;

	networkSignature = signature;
	const previous = networkSelect.value;
	networkSelect.textContent = "";

	for (const candidate of list) {
		const option = document.createElement("option");
		option.value = candidate.address;

		const kind = candidate.isAny
			? ""
			: candidate.isPrivate
				? "private"
				: candidate.isLinkLocal
					? "link-local"
					: "other";

		option.textContent = candidate.isAny
			? `${candidate.address} — ${candidate.interfaceName}`
			: `${candidate.address} — ${candidate.interfaceName}${kind ? ` (${kind})` : ""}`;

		networkSelect.appendChild(option);
	}

	if (list.some((c) => c.address === previous))
		networkSelect.value = previous;
}

function render(data) {
	const state = data.state ?? "starting";
	setStatus(STATE_LABELS[state] ?? state, STATE_KINDS[state]);

	const isSetup = state === "setup";
	
	populateNetworks(data.networkCandidates);
	setupCard.classList.toggle("hidden", !isSetup);

	const isListening =
		state === "waiting" ||
		state === "authenticating" ||
		state === "streaming";
	
	stopListeningBtn.classList.toggle("hidden", !isListening);	
	
	if (!codecRequestInFlight)
		codecSelect.value = data.codec === "h264" ? "h264" : "jpeg";

	pinEl.textContent = data.pin ? data.pin.replace(/^(\d{4})(\d{4})$/, "$1 $2") : "------";
	fingerprintEl.textContent = data.fingerprint || "...";
	listenAddressEl.textContent = data.listenAddress || (isSetup ? "Not listening yet" : "...");

	reachableEl.textContent = "";
	for (const address of data.reachableAddresses ?? []) {
		const item = document.createElement("li");
		item.textContent = address;
		reachableEl.appendChild(item);
	}

	viewerEl.textContent = data.viewerAddress || "Waiting for a viewer...";

	const stream = data.stream;

	monitorsEl.textContent = data.monitorCount > 0 ? String(data.monitorCount) : "-";
	selectedMonitorEl.textContent =
		data.monitorCount > 0 && data.selectedMonitor >= 0 ? String(data.selectedMonitor + 1) : "-";
	fpsEl.textContent = stream ? `${Math.round(stream.fps)} fps` : "-";
	targetFpsEl.textContent = `${data.targetFps ?? "-"} fps`;
	qualityEl.textContent = stream ? String(stream.quality) : "-";
	bitrateEl.textContent = stream ? formatBitrate(stream.bytesPerSecond) : "-";
	skippedEl.textContent = stream ? String(stream.skipped) : "-";
	sessionCountEl.textContent = String(data.sessionCount ?? 0);
	sessionTimeEl.textContent = formatDuration(data.sessionStartedAt);
	streamCodecEl.textContent = stream ? formatCodec(stream.codec) : "-";

	renderEvents(data.events);

	if (data.lastError) {
		errorEl.textContent = data.lastError;
		errorCard.classList.remove("hidden");
	}
	else {
		errorEl.textContent = "";
		errorCard.classList.add("hidden");
	}
}

codecSelect.addEventListener("change", async () => {
	codecRequestInFlight = true;
	codecSelect.disabled = true;

	try {
		const response = await fetch("/api/settings", {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ codec: codecSelect.value }),
		});

		const body = await response.json().catch(() => null);
		if (!response.ok)
			throw new Error(body?.error || `HTTP ${response.status}`);

		render(body);
	}
	catch (err) {
		console.error("Failed to update codec", err);
		setStatus(err.message || "Could not update codec", "err");
	}
	finally {
		codecRequestInFlight = false;
		codecSelect.disabled = false;
	}
});

startListeningBtn.addEventListener("click", async () => {
	const address = networkSelect.value;
	if (!address)
		return;

	startListeningBtn.disabled = true;

	try {
		const response = await fetch("/api/listen", {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: JSON.stringify({ address }),
		});

		const body = await response.json().catch(() => null);
		if (!response.ok)
			throw new Error(body?.error || `HTTP ${response.status}`);

		render(body);
	}
	catch (err) {
		console.error("Failed to start listening", err);
		setStatus(err.message || "Could not start listening", "err");
	}
	finally {
		startListeningBtn.disabled = false;
	}
});

stopListeningBtn.addEventListener("click", async () => {
	stopListeningBtn.disabled = true;

	try {
		const response = await fetch("/api/listen/stop", { method: "POST" });
		const body = await response.json().catch(() => null);

		if (!response.ok)
			throw new Error(body?.error || `HTTP ${response.status}`);

		render(body);
	}
	catch (err) {
		console.error("Failed to stop listening", err);
		setStatus(err.message || "Could not stop listening", "err");
	}
	finally {
		stopListeningBtn.disabled = false;
	}
});

async function refresh() {
	try {
		const response = await fetch("/api/status", { cache: "no-store" });
		if (!response.ok)
			throw new Error(`HTTP ${response.status}`);

		render(await response.json());
	}
	catch (err) {
		setStatus("Host UI unreachable", "err");
		console.error("Failed to fetch host status", err);
	}

	setTimeout(refresh, REFRESH_MS);
}

refresh();