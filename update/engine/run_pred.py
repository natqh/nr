# Loads pred.js (long arms, prediction) and fly.js (PSA) into Gorilla Tag. If the game is open it attaches without restarting it;
# otherwise it starts the game. The scripts then stay in the game, even with USB unplugged,
# until the game closes.
#   python run_pred.py          load it and show stats
#   python run_pred.py arm 2    change arm length (1 = normal)
#   python run_pred.py pred 100 change prediction in ms (50 = about normal)
#   python run_pred.py psa 3    change PSA speed in m/s (0 = off)
#   python run_pred.py stats    show stats again
import os, pathlib, subprocess, sys, threading, time
import frida

PKG = 'com.AnotherAxiom.GorillaTag'
ACTIVITY = PKG + '/com.unity3d.player.UnityPlayerGameActivity'
SERVER = '/data/local/tmp/frida-server'
HERE = pathlib.Path(__file__).parent
def adb(command):
    return subprocess.run(['adb', 'shell', command], capture_output=True, text=True, timeout=30).stdout.strip()

def start_server():
    if adb('pidof frida-server'):
        return
    # something on the headset removes the server, so push it again when missing
    if not adb(f'ls {SERVER} 2>/dev/null'):
        subprocess.run(['adb', 'push', str(HERE / 'frida-server'), SERVER], check=True)
    adb(f'chmod 755 {SERVER}; su -c "{SERVER} -D"; sleep 2')
    if not adb('pidof frida-server'):
        sys.exit('frida-server did not start. Is the headset still rooted?')

def inject(session, source, export=None):
    script = session.create_script(source)
    script.on('message', lambda message, data: print(message, flush=True))
    script.load()
    result = getattr(script.exports_sync, export)() if export else None
    script.eternalize()  # keep it in the game after this program or USB goes away
    return result

def load(device, pid):
    session = device.attach(pid)
    read = lambda name: (HERE / name).read_text(encoding='utf8')
    # older copies remove themselves when the generation changes; give them time to do it
    generation = str(int(time.time()))
    adb(f'setprop debug.gtag.generation {generation}')
    time.sleep(1.5)
    header = f'const GENERATION = "{generation}";\n'
    if adb('getprop debug.gtag.hooked') == str(pid):
        # this game holds an early pred.js that cannot remove itself
        print('Arm script changes need a game restart. Loading only PSA.', flush=True)
    else:
        inject(session, header + read('pred.js'))
    inject(session, header + read('il2cpp-bridge.js') + '\n' + read('fly.js'))
    adb(f'setprop debug.gtag.hooked {pid}')  # tells autoload.py this game process already has the mod
    print('Loaded.', flush=True)

def start_game(device):
    caught = threading.Event()
    game = {}
    def on_spawn(spawn):
        if spawn.identifier == PKG and not caught.is_set():
            game['pid'] = spawn.pid
            caught.set()
        else:
            device.resume(spawn.pid)
    device.on('spawn-added', on_spawn)
    device.enable_spawn_gating()
    try:
        adb(f'am start -n {ACTIVITY}')
        if not caught.wait(20):
            sys.exit('Game process was not caught at startup.')
        load(device, game['pid'])
        device.resume(game['pid'])
    finally:
        device.disable_spawn_gating()

def show_stats():
    subprocess.run(['adb', 'logcat', '-T', '1', '-v', 'brief', '-s', 'gtagarms'])

args = sys.argv[1:]
if args[:1] in (['arm'], ['pred'], ['psa']):
    adb(f'setprop debug.gtag.{args[0]} {float(args[1])}')
    print(args[0], 'set to', float(args[1]))
elif args == ['stats']:
    show_stats()
else:
    start_server()
    pid = adb(f'pidof {PKG}')
    serial = os.environ.get('ANDROID_SERIAL')  # set by autoload.py to target the wireless headset
    device = frida.get_device(serial, timeout=10) if serial else frida.get_usb_device(timeout=10)
    if pid:
        load(device, int(pid))
    else:
        adb("setprop debug.gtag.arm ''; setprop debug.gtag.pred ''; setprop debug.gtag.psa ''")  # back to the defaults in the scripts
        start_game(device)
    if args != ['load']:  # 'load' (used by autoload.py) loads and exits; it streams logs itself
        show_stats()
