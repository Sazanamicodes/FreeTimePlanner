self.addEventListener('install', event => event.waitUntil(self.skipWaiting()));
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));
// No offline fetch cache: the Interactive Server app still needs its server connection.
self.addEventListener('push', event => {
  event.waitUntil((async () => {
    let data = {};
    try { data = event.data?.json() || {}; } catch { }
    if (data.expiresAt && Date.now() > data.expiresAt) return;
    await self.registration.showNotification(String(data.title || 'FreeTime Planner').slice(0, 160), {
      body: String(data.body || 'Open your planner for an update.').slice(0, 500),
      icon: new URL('icons/icon-192.png', self.registration.scope).href,
      badge: new URL('icons/icon-192.png', self.registration.scope).href,
      tag: String(data.tag || 'planner-update'),
      data: { url: data.url || './?notification=1' }
    });
  })());
});
self.addEventListener('notificationclick', event => {
  event.notification.close();
  event.waitUntil((async () => {
    let target = new URL(event.notification.data?.url || './?notification=1', self.registration.scope);
    if (target.origin !== self.location.origin) target = new URL(self.registration.scope);
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    const existing = windows.find(client => new URL(client.url).origin === target.origin);
    if (existing) { await existing.navigate(target.href); await existing.focus(); }
    else await self.clients.openWindow(target.href);
  })());
});
