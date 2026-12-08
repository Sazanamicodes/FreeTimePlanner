let registration;
function deviceId() {
  let id = localStorage.getItem('freetime-push-device');
  if (!id) { id = crypto.randomUUID(); localStorage.setItem('freetime-push-device', id); }
  return id;
}
function publicKeyBytes(value) {
  const padded = value.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - value.length % 4) % 4);
  return Uint8Array.from(atob(padded), x => x.charCodeAt(0));
}
export async function initialize(button, dotnet, publicKey) {
  if (!window.isSecureContext) return { supported: false, message: 'Phone notifications require this site to use HTTPS.' };
  const ios = /iPad|iPhone|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  if (ios && !(matchMedia('(display-mode: standalone)').matches || navigator.standalone))
    return { supported: false, message: 'On iPhone, use Safari: Share > Add to Home Screen. Open that icon, then enable notifications.' };
  if (!('serviceWorker' in navigator) || !('PushManager' in window) || !('Notification' in window))
    return { supported: false, message: 'This browser does not support Web Push. Try an updated browser.' };
  registration = await navigator.serviceWorker.register(new URL('./service-worker.js', import.meta.url), { scope: new URL('./', import.meta.url).pathname });
  await navigator.serviceWorker.ready;
  // This listener runs on the device's original tap, preserving iOS user activation.
  button.onclick = async () => {
    if (button.disabled) return;
    const permissionRequest = Notification.requestPermission();
    button.disabled = true;
    try {
      const permission = await permissionRequest;
      if (permission !== 'granted') throw new Error('Notifications were not allowed. You can change this in browser or phone settings.');
      const sub = await registration.pushManager.getSubscription() || await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: publicKeyBytes(publicKey) });
      const json = sub.toJSON();
      await dotnet.invokeMethodAsync('RegisterDevice', { endpoint: json.endpoint, keys: json.keys, deviceId: deviceId() });
    } catch (error) { await dotnet.invokeMethodAsync('NotificationError', error.message || 'Could not enable notifications.'); }
    finally { button.disabled = false; }
  };
  const sub = await registration.pushManager.getSubscription();
  return { supported: true, deviceId: deviceId(), subscribed: !!sub && Notification.permission === 'granted', message: '' };
}
export async function unsubscribe() {
  const sub = await registration?.pushManager.getSubscription();
  if (sub) await sub.unsubscribe();
}
export function detach(button) { if (button) button.onclick = null; }
