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

const REFRESH_MS = 1000;

const STATE_LABELS = {
	starting: "Starting...",
	waiting: "Waiting for viewer",
	authenticating: "Authenticating...",
	streaming: "Streaming",
	stopped: "Stopped",
};

const STATE_KINDS = {
	streaming: "ok",
	authenticating: "warn",
	stopped: "err",
};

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

function render(data) {
	const state = data.state ?? "starting";
	setStatus(STATE_LABELS[state] ?? state, STATE_KINDS[state]);

	pinEl.textContent = data.pin ? data.pin.replace(/^(\d{4})(\d{4})$/, "$1 $2") : "------";
	fingerprintEl.textContent = data.fingerprint || "...";
	listenAddressEl.textContent = data.listenAddress || "...";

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