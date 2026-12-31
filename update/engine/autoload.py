# Watches for the headset on wireless adb and, each boot, roots it with the bare
# vanta_q2 exploit (no manager app), starts frida-server, and loads pred.js + fly.js.
# Then it streams the on-device log so you can watch it. When the headset reboots or
# drops off wifi, it goes back to waiting and does it all again on reconnect.
#
# Double-click autoload.bat to run it in a cmd window. Ctrl-C stops it.
#
# Wireless debugging must already be on and the headset reachable at HEADSET below.
# The exploit values are pinned to the current OS build; a Quest update breaks them.
import socket, subprocess, sys, time, pathlib
from concurrent.futures import ThreadPoolExecutor

HEADSET = sys.argv[1] if len(sys.argv) > 1 else '192.168.0.152:5555'   # ip:port; the scan below finds it if the ip changes
PORT = 5555
HERE = pathlib.Path(__file__).parent
SX = '/data/local/tmp/.sx7k'     # where the exploit runs
# the exact cold-root launch, copied from how raspsu runs it on this OS build
BUILD = '52371960030000150'
EXPLOIT = (f'cd {SX} && env MOCHI_STORM=1024 MOCHI_SLO=1500 MOCHI_SHI=3000 '
           f'MOCHI_CLO=150 MOCHI_CHI=150 nohup ./vanta_q2 -b {BUILD} -a 60000 '
           f'-n 512 -f 2547 -l {SX}/q2log >{SX}/q2out 2>&1 </dev/null &')


def log(text):
    print(time.strftime('%H:%M:%S '), text, flush=True)


def adb(*args, timeout=40, check=False):
    r = subprocess.run(['adb', '-s', HEADSET, *args], capture_output=True, text=True, timeout=timeout)
    if check and r.returncode != 0:
        raise RuntimeError(' '.join(args) + ': ' + (r.stderr or r.stdout).strip())
    return r.stdout.strip()


def shell(cmd, timeout=40):
    return adb('shell', cmd, timeout=timeout)


def port_open(ip):
    s = socket.socket()
    s.settimeout(0.4)
    try:
        s.connect((ip, PORT))
        return ip
    except OSError:
        return None
    finally:
        s.close()


def scan_for_headset():
    # the ip can change across reboots (DHCP); sweep this /24 for an open adb port
    base = HEADSET.split(':')[0].rsplit('.', 1)[0]
    hosts = [f'{base}.{n}' for n in range(1, 255)]
    with ThreadPoolExecutor(max_workers=64) as pool:
        for ip in pool.map(port_open, hosts):
            if ip:
                return f'{ip}:{PORT}'
    return None


def connect():
    # returns True once the headset is a usable adb device; follows a changed ip
    global HEADSET
    subprocess.run(['adb', 'connect', HEADSET], capture_output=True, text=True, timeout=15)
    r = subprocess.run(['adb', '-s', HEADSET, 'get-state'], capture_output=True, text=True, timeout=10)
    if r.stdout.strip() == 'device':
        return True
    found = scan_for_headset()
    if found and found != HEADSET:
        log(f'headset ip changed, now {found}')
        HEADSET = found
        subprocess.run(['adb', 'connect', HEADSET], capture_output=True, text=True, timeout=15)
        r = subprocess.run(['adb', '-s', HEADSET, 'get-state'], capture_output=True, text=True, timeout=10)
        return r.stdout.strip() == 'device'
    return False


def frida_up():
    return bool(shell('pidof frida-server'))


def send_root_shell(script):
    # one-shot root shell the bare exploit opens on 127.0.0.1:4444
    quoted = script.replace("'", "'\\''")
    return shell(f"printf '%s\\n' '{quoted}' | toybox nc -w6 127.0.0.1 4444", timeout=30)


def ensure_frida():
    if frida_up():
        log('frida-server already running')
        return True
    log('no frida-server; rooting with bare exploit (no manager app)')
    shell(f'mkdir -p {SX}')
    for name in ('vanta_q2', 'frida-server'):
        adb('push', str(HERE / 'vanta' / name) if name == 'vanta_q2' else str(HERE / name),
            f'{SX}/{name}')
    shell(f'chmod 755 {SX}/vanta_q2 {SX}/frida-server')
    log('running kernel exploit, waiting for root shell on 4444...')
    # the backgrounded exploit keeps the adb pipe open, so the launch call never returns;
    # fire it with a short timeout and move on to poll 4444 (the process is running by then)
    try:
        shell(EXPLOIT, timeout=8)
    except subprocess.TimeoutExpired:
        pass
    for _ in range(20):
        time.sleep(1)
        if 'uid=0' in shell('echo id | toybox nc -w2 127.0.0.1 4444'):
            break
    else:
        log('root shell never came up; exploit may have failed this boot')
        return False
    log('root shell up; starting frida-server through it')
    send_root_shell(f'setsid {SX}/frida-server -D >/dev/null 2>&1 &')
    for _ in range(10):
        time.sleep(1)
        if frida_up():
            log('frida-server is up (root, no manager)')
            return True
    log('frida-server did not start')
    return False


def load_scripts():
    log('loading pred.js + fly.js into Gorilla Tag')
    import os
    env = dict(os.environ, ANDROID_SERIAL=HEADSET)  # adb and frida both target the wireless headset
    r = subprocess.run([sys.executable, str(HERE / 'run_pred.py'), 'load'], timeout=60,
                       capture_output=True, text=True, env=env)
    for line in (r.stdout + r.stderr).splitlines():
        log('  ' + line)
    return 'Loaded.' in r.stdout


PKG = 'com.AnotherAxiom.GorillaTag'


def game_pid():
    return shell(f'pidof {PKG}')


def mod_loaded(pid):
    # run_pred.py writes the pid it loaded into this prop; a reopened game has a new pid
    return bool(pid) and shell('getprop debug.gtag.hooked') == pid


def session():
    # keeps the mod loaded into whatever Gorilla Tag process is current, reloading when you
    # close and reopen it, and streams the log. Returns when the headset drops (reboot/wifi off).
    log('ready. open Gorilla Tag; the mod (re)loads each time you open it. ctrl-c to stop.')
    logs = subprocess.Popen(['adb', '-s', HEADSET, 'logcat', '-s', 'gtagarms'])
    try:
        had = False
        while logs.poll() is None:          # logcat ends when the headset drops
            pid = game_pid()
            if had and not pid:
                log('Gorilla Tag closed')
            had = bool(pid)
            if pid and not mod_loaded(pid):
                log(f'Gorilla Tag open (pid {pid}); loading mod')
                load_scripts()
            time.sleep(2)
    finally:
        logs.terminate()


def main():
    log(f'autoload watching {HEADSET}; wifi adb comes back on its own at boot')
    waiting = False
    while True:
        if not connect():
            if not waiting:
                log('waiting for headset')
                waiting = True
            time.sleep(3)
            continue
        waiting = False
        log('headset connected')
        if not ensure_frida():
            time.sleep(5)
            continue
        session()


if __name__ == '__main__':
    try:
        main()
    except KeyboardInterrupt:
        log('stopped')
