// 1. Long arms: scales each controller's distance from your chest by armScale, in every direction.
//    Hands held close stay where they really are; the extra length fades in as you reach out.
// 2. Prediction: 1:1 like SteamVR. Each controller is placed at its current position plus its
//    velocity times predMs, and turned by its turning speed times predMs. No smoothing, no cap.
// Change them live with: python run_pred.py arm 1.1   and   python run_pred.py pred 100
// run_pred.py loads this either before OpenXR starts, or into a game that is already running.
// It also defines GENERATION: when a newer copy is loaded, this one removes itself.
// It keeps working after USB is unplugged, so stats go to logcat (tag gtagarms).
// The work done for every pose is in C, because JavaScript there costs FPS.
let armScale = 1.1;      // 1 = normal arms, 1.1 = 10% longer
let predMs = 100;       // total, counted from now; the game by itself uses about 50
const NEAR_M = 0.2;     // closer to the chest than this: hand not moved
const FULL_M = 0.5;     // from here on: full armScale
const CHEST_DROP_M = 0.25; // chest height below the headset, in metres

const state = Memory.alloc(16384); // larger than the C struct below; Frida zero-fills it
const native = new CModule(`
#include <gum/guminterceptor.h>

#define MAX_SPACES 64

typedef int (*Locate)(void *space, void *base, long long time, void *location);

/* a space that may turn out to be a controller, see learn() */
typedef struct {
  void *space, *base;
  int calls, moves, seen;
  float last[3], nearest, farthest;
} Candidate;

typedef struct {
  float arm, pred, nearM, fullM, chestDrop; /* pred in seconds */
  int late;
  Locate locate;
  void *headSpace;
  int spaceCount, candidateCount;
  void *spaces[MAX_SPACES];
  Candidate candidates[MAX_SPACES];
  int calls, controller, changed, invalid, failed;
  float lastPush, lastReach, gameLead;
} State;

/* XrSpaceVelocity */
typedef struct {
  int type; void *next; unsigned long long flags;
  float linear[3], angular[3];
} Velocity;

/* XrSpaceLocation */
typedef struct {
  int type; void *next; unsigned long long flags;
  float orientation[4]; float position[3];
} Location;

typedef struct {
  int index;           /* controller number, or -1 */
  void *space, *base;
  Location *location;
  long long now, time; /* time = the one the game asked for */
} Call;

extern State state;
extern int clock_gettime(int clock, long long *ts);

static float root(float x) {
  union { float f; int i; } guess;
  int n;
  if (x <= 0.0f) return 0.0f;
  guess.f = x;
  guess.i = (guess.i >> 1) + 0x1fbd1df5;
  for (n = 0; n != 3; n++) guess.f = 0.5f * (guess.f + x / guess.f);
  return guess.f;
}

static float length(float *v) { return root(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]); }

static int position(void *space, void *base, long long time, float *out) {
  Location l;
  int i;
  l.type = 42; /* XR_TYPE_SPACE_LOCATION */
  l.next = 0;
  l.flags = 0;
  if (state.locate(space, base, time, &l) != 0 || !(l.flags & 2)) return 0;
  for (i = 0; i != 3; i++) out[i] = l.position[i];
  return 1;
}

/* r = a * b, quaternions as x y z w */
static void multiply(float *a, float *b, float *r) {
  float q[4];
  int i;
  q[0] = a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1];
  q[1] = a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0];
  q[2] = a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3];
  q[3] = a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2];
  for (i = 0; i != 4; i++) r[i] = q[i];
}

/* turns orientation q by angular velocity w (rad/s, in the base space) for some seconds */
static void turn(float *q, float *w, float seconds) {
  float speed = length(w), x, d[4], size;
  int i;
  if (speed < 0.0001f) return;
  x = speed * seconds / 16.0f; /* an eighth of the half angle: small enough for a short series */
  for (i = 0; i != 3; i++) d[i] = w[i] / speed * (x - x * x * x / 6.0f + x * x * x * x * x / 120.0f);
  d[3] = 1.0f - x * x / 2.0f + x * x * x * x / 24.0f;
  for (i = 0; i != 3; i++) multiply(d, d, d); /* doubles the angle each time */
  multiply(d, q, q);
  size = root(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
  for (i = 0; i != 4; i++) q[i] /= size;
}

/* puts the controller where it will be after state.pred seconds at its current velocity */
static void predict(Call *call) {
  Velocity v;
  Location l;
  float *p = call->location->position, moved[3], lead;
  int i;
  v.type = 43; /* XR_TYPE_SPACE_VELOCITY */
  v.next = 0;
  v.flags = 0;
  l.type = 42;
  l.next = &v;
  l.flags = 0;
  if (state.locate(call->space, call->base, call->now, &l) != 0 || !(l.flags & 2)) return;
  if (!(v.flags & 1)) {
    /* no velocity given: work it out from the pose the game asked for */
    lead = (float) (call->time - call->now) / 1000000000.0f;
    if (lead < 0.005f) return;
    for (i = 0; i != 3; i++) v.linear[i] = (p[i] - l.position[i]) / lead;
  }
  for (i = 0; i != 3; i++) {
    moved[i] = l.position[i] + v.linear[i] * state.pred - p[i];
    p[i] += moved[i];
  }
  state.lastPush = length(moved);
  if ((v.flags & 2) && (l.flags & 1)) {
    turn(l.orientation, v.angular, state.pred);
    for (i = 0; i != 4; i++) call->location->orientation[i] = l.orientation[i];
  }
}

void addSpace(void *space) {
  int i;
  for (i = 0; i != state.spaceCount; i++) if (state.spaces[i] == space) return;
  if (state.spaceCount == MAX_SPACES) return;
  state.spaces[state.spaceCount] = space;
  state.spaceCount++;
}

/* In a running game the controller spaces were created before we arrived, so recognise them:
   a controller keeps moving, and its distance from the head changes. The head keeps a fixed
   distance from itself, and fixed spaces such as the floor do not keep moving. */
static void learn(Call *call) {
  Candidate *c = 0;
  float head[3], moved[3], apart[3], distance;
  int i;
  if (!state.headSpace) return;
  for (i = 0; i != state.candidateCount; i++)
    if (state.candidates[i].space == call->space && state.candidates[i].base == call->base) c = &state.candidates[i];
  if (!c) {
    if (state.candidateCount == MAX_SPACES) return;
    c = &state.candidates[state.candidateCount];
    state.candidateCount++;
    c->space = call->space;
    c->base = call->base;
    c->nearest = 1e9f;
  }
  if (c->calls++ % 10 != 0 || !(call->location->flags & 2)) return;
  if (!position(state.headSpace, call->base, call->time, head)) return;
  if (length(head) < 0.0001f) return; /* located relative to the head itself */
  for (i = 0; i != 3; i++) {
    moved[i] = call->location->position[i] - c->last[i];
    apart[i] = call->location->position[i] - head[i];
    c->last[i] = call->location->position[i];
  }
  if (c->seen && length(moved) > 0.005f) c->moves++;
  c->seen = 1;
  distance = length(apart);
  if (distance < c->nearest) c->nearest = distance;
  if (distance > c->farthest) c->farthest = distance;
  if (c->moves >= 10 && c->farthest - c->nearest > 0.05f) addSpace(call->space);
}

void onEnter(GumInvocationContext *ic) {
  Call *call = GUM_IC_GET_INVOCATION_DATA(ic, Call);
  long long ts[2];
  int i;
  call->space = gum_invocation_context_get_nth_argument(ic, 0);
  call->base = gum_invocation_context_get_nth_argument(ic, 1);
  call->time = (long long) gum_invocation_context_get_nth_argument(ic, 2);
  call->location = gum_invocation_context_get_nth_argument(ic, 3);
  call->index = -1;
  state.calls++;
  for (i = 0; i != state.spaceCount; i++) if (state.spaces[i] == call->space) call->index = i;
  if (call->index < 0) return;
  state.controller++;
  clock_gettime(1, ts); /* CLOCK_MONOTONIC, which Quest XrTime uses, in nanoseconds */
  call->now = ts[0] * 1000000000LL + ts[1];
  state.gameLead = (float) ((call->time - call->now) / 1000000LL);
}

void onLeave(GumInvocationContext *ic) {
  Call *call = GUM_IC_GET_INVOCATION_DATA(ic, Call);
  float *p = call->location->position, now[3], v[3], size, t, scale;
  int i;
  if ((int) (gsize) gum_invocation_context_get_return_value(ic) != 0) {
    if (call->index >= 0) state.failed++;
    return;
  }
  if (call->index < 0) {
    if (state.late) learn(call);
    return;
  }
  if (!(call->location->flags & 2)) { state.invalid++; return; }
  predict(call);

  if (!state.headSpace || !position(state.headSpace, call->base, call->time, now)) {
    return;
  }
  now[1] -= state.chestDrop;
  for (i = 0; i != 3; i++) v[i] = p[i] - now[i];
  size = length(v);
  t = (size - state.nearM) / (state.fullM - state.nearM);
  if (t < 0.0f) t = 0.0f;
  if (t > 1.0f) t = 1.0f;
  scale = 1.0f + (state.arm - 1.0f) * t * t * (3.0f - 2.0f * t); /* smooth fade, no jump */
  for (i = 0; i != 3; i++) p[i] = now[i] + v[i] * scale;
  state.lastReach = size * scale;
  state.changed++;
}

int configure(float *v, Locate locate, void *headSpace, int late) {
  state.arm = v[0]; state.pred = v[1];
  state.nearM = v[2]; state.fullM = v[3]; state.chestDrop = v[4];
  state.locate = locate; state.headSpace = headSpace; state.late = late;
  return sizeof(State);
}

void readStats(float *out) {
  out[0] = state.spaceCount; out[1] = state.calls; out[2] = state.controller; out[3] = state.changed;
  out[4] = state.invalid; out[5] = state.failed; out[6] = state.lastPush * 100.0f;
  out[7] = state.lastReach * 100.0f; out[8] = state.gameLead;
}
`, { state, clock_gettime: Module.getGlobalExportByName('clock_gettime') });
globalThis.keepNative = [native, state]; // the hooks need these for as long as the game runs

const configureNative = new NativeFunction(native.configure, 'int', ['pointer', 'pointer', 'pointer', 'int']);
const addSpace = new NativeFunction(native.addSpace, 'void', ['pointer']);
const readStats = new NativeFunction(native.readStats, 'void', ['pointer']);
const settings = Memory.alloc(20);
let locateAddress = NULL;
let headSpace = NULL; // our own VIEW space, used to find the chest
let late = false;     // true when loaded into a game that was already running
function configure() {
  [armScale, predMs / 1000, NEAR_M, FULL_M, CHEST_DROP_M].forEach((value, i) => settings.add(i * 4).writeFloat(value));
  const size = configureNative(settings, locateAddress, headSpace, late ? 1 : 0);
  if (size > 16384) throw new Error('state block too small: ' + size);
}
configure();

const logWrite = new NativeFunction(
  Module.getGlobalExportByName('__android_log_write'), 'int', ['int', 'pointer', 'pointer']);
const logTag = Memory.allocUtf8String('gtagarms');
function log(text) {
  console.log(text);
  logWrite(4, logTag, Memory.allocUtf8String(text));
}

const statNames = ['spaces', 'calls', 'controller', 'changed', 'invalid', 'failed', 'lastPushCm', 'lastReachCm', 'gameLeadMs'];
const statValues = Memory.alloc(statNames.length * 4);
function stats() {
  readStats(statValues);
  const all = { armScale, predMs, headSpace: !headSpace.isNull() };
  statNames.forEach((name, i) => { all[name] = Math.round(statValues.add(i * 4).readFloat() * 10) / 10; });
  return all;
}

// settings can be changed from adb, for example: setprop debug.gtag.arm 1.1
const getProperty = new NativeFunction(
  Module.getGlobalExportByName('__system_property_get'), 'int', ['pointer', 'pointer']);
const propertyValue = Memory.alloc(92);
const names = {};
function readProperty(name) {
  names[name] = names[name] || Memory.allocUtf8String('debug.gtag.' + name);
  return getProperty(names[name], propertyValue) > 0 ? propertyValue.readCString() : '';
}

const listeners = [];
const timers = [
  setInterval(() => log(JSON.stringify(stats())), 5000),
  setInterval(() => {
    const newest = readProperty('generation');
    if (newest !== '' && newest !== GENERATION) {
      listeners.forEach(listener => listener.detach());
      timers.forEach(clearInterval);
      log('old arms removed');
      return;
    }
    const scale = parseFloat(readProperty('arm'));
    if (scale > 0) armScale = scale;
    const pred = parseFloat(readProperty('pred'));
    if (pred >= 0) predMs = pred;
    configure();
  }, 1000)
];

let getProc = null;   // xrGetInstanceProcAddr
let instance = NULL;

function createHeadSpace(session) {
  const out = Memory.alloc(8);
  if (getProc(instance, Memory.allocUtf8String('xrCreateReferenceSpace'), out) !== 0) return;
  const create = new NativeFunction(out.readPointer(), 'int', ['pointer', 'pointer', 'pointer']);
  // XrReferenceSpaceCreateInfo: type 0, next 8, space type 16, orientation 20, position 36
  const info = Memory.alloc(48);
  info.writeU32(37);          // XR_TYPE_REFERENCE_SPACE_CREATE_INFO
  info.add(16).writeU32(1);   // XR_REFERENCE_SPACE_TYPE_VIEW
  info.add(32).writeFloat(1); // identity orientation
  const result = create(session, info, out);
  if (result !== 0) { log('head space failed: ' + result); return; }
  headSpace = out.readPointer();
  configure();
}

function hookCreateActionSpace(address) {
  listeners.push(Interceptor.attach(address, {
    onEnter(args) { this.session = args[0]; this.out = args[2]; },
    onLeave(result) {
      if (result.toInt32() !== 0) return;
      addSpace(this.out.readPointer());
      if (headSpace.isNull()) createHeadSpace(this.session);
    }
  }));
}

function hookLocateSpace(address) {
  locateAddress = address;
  configure();
  listeners.push(Interceptor.attach(address, { onEnter: native.onEnter, onLeave: native.onLeave }));
}

const hooks = { xrLocateSpace: hookLocateSpace, xrCreateActionSpace: hookCreateActionSpace };
const hooked = new Set();

// Runs as soon as the loader is mapped, before the game can call into it.
function hookLoader(loader) {
  const address = loader.getExportByName('xrGetInstanceProcAddr');
  getProc = new NativeFunction(address, 'int', ['pointer', 'pointer', 'pointer']);
  listeners.push(Interceptor.attach(address, {
    onEnter(args) {
      if (!args[0].isNull()) instance = args[0];
      this.name = args[1].readCString();
      this.out = args[2];
    },
    onLeave(result) {
      const hook = hooks[this.name];
      if (hook && result.toInt32() === 0 && !hooked.has(this.name)) {
        hooked.add(this.name);
        hook(this.out.readPointer());
        log(this.name + ' hooked');
      }
    }
  }));
  log('OpenXR loader hooked');
}

// Asks the loader for a function; only the real instance handle gives a result.
function lookUp(candidate, name) {
  const out = Memory.alloc(8);
  return getProc(candidate, Memory.allocUtf8String(name), out) === 0 ? out.readPointer() : null;
}

// The loader keeps the instance handle in an object that its own data points to.
function findInstance(loader) {
  const tried = new Set();
  const attempt = value => {
    const key = value.toString();
    if (value.isNull() || tried.has(key)) return false;
    tried.add(key);
    return lookUp(value, 'xrLocateSpace') !== null;
  };
  for (const range of loader.enumerateRanges('rw-')) {
    for (let offset = 0; offset + 8 <= range.size; offset += 8) {
      const object = range.base.add(offset).readPointer().and(ptr('0x00ffffffffffffff'));
      const target = object.isNull() ? null : Process.findRangeByAddress(object);
      if (target === null || !target.protection.startsWith('rw')) continue;
      const left = target.base.add(target.size).sub(object).toInt32();
      for (let field = 0; field + 8 <= Math.min(left, 256); field += 8) {
        const value = object.add(field).readPointer();
        if (attempt(value)) return value;
      }
    }
  }
  return null;
}

function hookRunningGame(loader) {
  late = true;
  getProc = new NativeFunction(loader.getExportByName('xrGetInstanceProcAddr'), 'int', ['pointer', 'pointer', 'pointer']);
  const found = findInstance(loader);
  if (found === null) { log('no OpenXR instance found, nothing hooked'); return; }
  instance = found;
  const waitFrame = Interceptor.attach(lookUp(instance, 'xrWaitFrame'), {
    onEnter(args) { this.session = args[0]; },
    onLeave() {
      if (!headSpace.isNull()) return;
      createHeadSpace(this.session);
      waitFrame.detach();
    }
  });
  hookLocateSpace(lookUp(instance, 'xrLocateSpace'));
  log('attached to running game, move both hands around');
}

const loaded = Process.findModuleByName('libopenxr_loader.so');
if (loaded !== null) hookRunningGame(loaded);
else Process.attachModuleObserver({
  onAdded(module) {
    if (module.name === 'libopenxr_loader.so' && getProc === null) hookLoader(module);
  }
});
