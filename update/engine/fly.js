// PSA: hold either joystick forward to keep moving forward the way you face, until you let go.
// Only adds forward speed: gravity, jumps and any faster momentum stay as they are.
// Loaded after il2cpp-bridge.js by run_pred.py, which also defines
// GENERATION: when a newer copy is loaded, this one removes itself.
// Change speed live with: python run_pred.py psa 3   (metres per second, 0 = off)
let psaSpeed = 6;     // metres per second with the stick fully forward
const DEADZONE = 0.3; // ignore small stick movement
let liftSpeed = 14;   // max upward m/s with B held (right secondary button)
const LIFT_RAMP = 0.25; // seconds to ease from 0 to liftSpeed
let liftStart = 0;     // when the current B hold began

const flyLogWrite = new NativeFunction(
  Module.getGlobalExportByName('__android_log_write'), 'int', ['int', 'pointer', 'pointer']);
const flyLogTag = Memory.allocUtf8String('gtagarms');
function flyLog(text) {
  console.log(text);
  flyLogWrite(4, flyLogTag, Memory.allocUtf8String(text));
}

const flyGetProperty = new NativeFunction(
  Module.getGlobalExportByName('__system_property_get'), 'int', ['pointer', 'pointer']);
const flyPropertyValue = Memory.alloc(92);
function readProperty(name) {
  return flyGetProperty(name, flyPropertyValue) > 0 ? flyPropertyValue.readCString() : '';
}
const psaName = Memory.allocUtf8String('debug.gtag.psa');
const generationName = Memory.allocUtf8String('debug.gtag.generation');
const liftName = Memory.allocUtf8String('debug.gtag.lift');

const frameCount = Memory.alloc(4);
const flyStats = { pushing: 0, stick: 0, forwardSpeed: 0 };
let flyError = null;
let hook = null;
const timers = [
  setInterval(() => {
    const newest = readProperty(generationName);
    if (newest !== '' && newest !== GENERATION) {
      if (hook) hook.detach();
      timers.forEach(clearInterval);
      flyLog('old psa removed');
      return;
    }
    const speed = parseFloat(readProperty(psaName));
    if (speed >= 0) psaSpeed = speed;
    const lift = parseFloat(readProperty(liftName));
    if (lift >= 0) liftSpeed = lift;
  }, 1000),
  setInterval(() => flyLog('psa ' + JSON.stringify(Object.assign({ psaSpeed, frames: frameCount.readInt() }, flyStats)) +
    (flyError ? ' error: ' + flyError : '')), 5000)
];

Il2Cpp.perform(() => {
  const game = Il2Cpp.domain.assembly('Assembly-CSharp').image;
  const Poller = game.class('ControllerInputPoller');
  const Tagger = game.class('GorillaTagger');
  const taggerField = Tagger.field('_instance');

  const push = new NativeCallback(stick => {
      try {
        flyStats.stick = stick;
        if (psaSpeed === 0) return;
        const tagger = taggerField.value;
        if (tagger.isNull()) return;
        const forward = tagger.field('headCollider').value
          .method('get_transform').invoke().method('get_forward').invoke();
        let x = forward.field('x').value, z = forward.field('z').value;
        const length = Math.hypot(x, z);
        if (length < 0.05) return; // looking straight up or down
        x /= length; z /= length;
        const body = tagger.method('get_rigidbody').invoke();
        const velocity = body.method('get_linearVelocity').invoke();
        const vx = velocity.field('x').value, vz = velocity.field('z').value;
        const missing = psaSpeed * stick - (vx * x + vz * z);
        flyStats.forwardSpeed = Math.round((vx * x + vz * z) * 10) / 10;
        flyStats.pushing++;
        if (missing <= 0) return; // already moving forward faster than this
        velocity.field('x').value = vx + x * missing;
        velocity.field('z').value = vz + z * missing;
        body.method('set_linearVelocity').invoke(velocity);
      } catch (error) {
        flyError = String(error);
      }
  }, 'void', ['float']);

  const lift = new NativeCallback(() => {
      try {
        if (liftSpeed === 0) return;
        const now = Date.now();
        if (now - liftStart > 80) liftStart = now; // gap means a fresh press; restart the ramp
        const p = Math.min((now - liftStart) / (LIFT_RAMP * 1000), 1);
        const target = liftSpeed * (1 - (1 - p) * (1 - p) * (1 - p)); // ease-out cubic
        const tagger = taggerField.value;
        if (tagger.isNull()) return;
        const body = tagger.method('get_rigidbody').invoke();
        const velocity = body.method('get_linearVelocity').invoke();
        if (velocity.field('y').value >= target) return;
        velocity.field('y').value = target;
        body.method('set_linearVelocity').invoke(velocity);
      } catch (error) {
        flyError = String(error);
      }
  }, 'void', []);

  const pollerSlot = Memory.alloc(8);
  pollerSlot.writePointer(Poller.staticFieldsData.add(Poller.field('instance').offset));
  const check = new CModule(`
#include <gum/guminterceptor.h>
extern char **pollerSlot;
extern int frames;
extern void push(float stick);
extern void lift(void);
void onLeave(GumInvocationContext *ic) {
  char *poller = *(char **) pollerSlot;
  float x, y;
  frames++;
  if (poller == 0) return;
  x = *(float *) (poller + ${Poller.field('leftControllerPrimary2DAxis').offset});
  y = *(float *) (poller + ${Poller.field('leftControllerPrimary2DAxis').offset + 4});
  /* left stick only; forward must beat sideways, so a turn never flies */
  if (y >= ${DEADZONE}f && y > x && y > -x) push(y);
  if (*(unsigned char *) (poller + 198) != 0) lift(); /* B = rightControllerSecondaryButton */
}
`, { pollerSlot, frames: frameCount, push, lift });
  globalThis.keepPsa = [check, push, lift, pollerSlot]; // the hook needs these for as long as the game runs

  hook = Interceptor.attach(game.class('GorillaLocomotion.GTPlayer').method('LateUpdate', 0).virtualAddress,
    { onLeave: check.onLeave });
  flyLog('psa ready, hold a joystick forward');
}).catch(error => flyLog('psa failed: ' + error));
