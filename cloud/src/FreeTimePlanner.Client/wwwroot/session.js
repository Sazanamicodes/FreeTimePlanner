const idleMs = 5 * 60 * 1000;
let key, state, receiver, timer, lastWrite = 0;
let attached = false;
const activityEvents = ["pointerdown", "keydown", "wheel", "touchstart"];

function expired() {
    const elapsed = Date.now() - state.lastActivity;
    return elapsed < 0 || elapsed >= idleMs;
}
function persist() { sessionStorage.setItem(key, JSON.stringify(state)); lastWrite = Date.now(); }
function clearTimer() { if (timer) clearTimeout(timer); timer = null; }
function endSession(notify) {
    const id = state?.auth.clientSessionId;
    state = null; clearTimer();
    sessionStorage.removeItem(key);
    if (notify && id) receiver?.invokeMethodAsync("BrowserSessionExpired", id).catch(() => {});
}
function armTimer() {
    if (!state || timer) return;
    timer = setTimeout(() => { timer = null; check(); armTimer(); }, Math.max(1, idleMs - (Date.now() - state.lastActivity)));
}
function check() {
    if (!state) return false;
    if (expired()) { endSession(true); return false; }
    return true;
}
function activity(event) {
    if (!event.isTrusted || !check()) return;
    state.lastActivity = Date.now();
    if (Date.now() - lastWrite >= 1000) persist();
    armTimer();
}
function visibility() { if (check()) { persist(); armTimer(); } }
function flush() { if (check()) persist(); }
function validAuth(auth) {
    return auth && typeof auth.accessToken === "string" && auth.accessToken.length > 0 &&
        typeof auth.refreshToken === "string" && auth.refreshToken.length > 0 &&
        typeof auth.email === "string" && typeof auth.clientSessionId === "string" && auth.clientSessionId.length > 0 &&
        Number.isFinite(auth.refreshAtUnixMs);
}
export function initialize(dotnet, projectUrl) {
    dispose();
    receiver = dotnet;
    key = `freetimeplanner.session.v1:${new URL(document.baseURI).pathname}:${new URL(projectUrl).host}`;
    let saved, raw = null;
    try { raw = sessionStorage.getItem(key); saved = JSON.parse(raw || "null"); } catch { saved = null; }
    const hadSession = raw !== null;
    state = saved && validAuth(saved.auth) && Number.isFinite(saved.lastActivity) ? saved : null;
    let wasExpired = false;
    if (state && expired()) { wasExpired = true; endSession(false); }
    else if (!state && hadSession) sessionStorage.removeItem(key);
    for (const event of activityEvents) document.addEventListener(event, activity, {passive: true});
    document.addEventListener("visibilitychange", visibility);
    window.addEventListener("focus", visibility);
    window.addEventListener("pagehide", flush);
    attached = true;
    armTimer();
    return { auth: state?.auth ?? null, expired: wasExpired };
}
export function start(auth) {
    if (!validAuth(auth)) return false;
    state = {auth, lastActivity: Date.now()};
    try { persist(); } catch (error) { state = null; clearTimer(); throw error; }
    clearTimer(); armTimer(); return true;
}
export function replaceTokens(auth) {
    if (!check() || state.auth.clientSessionId !== auth.clientSessionId || !validAuth(auth)) return false;
    state.auth = auth;
    persist(); // Token rotation preserves the original user-activity timestamp.
    return true;
}
export function isActive() { return check(); }
export function clear(expectedId) {
    if (expectedId && state && state.auth.clientSessionId !== expectedId) return;
    endSession(false);
}
export function dispose() {
    clearTimer();
    if (attached) {
        for (const event of activityEvents) document.removeEventListener(event, activity);
        document.removeEventListener("visibilitychange", visibility);
        window.removeEventListener("focus", visibility);
        window.removeEventListener("pagehide", flush);
    }
    attached = false; receiver = null; state = null;
    // Keep sessionStorage for refresh; the browser owns its tab lifetime.
}
