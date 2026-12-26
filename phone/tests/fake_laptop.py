"""A pretend laptop with made-up data. Pairs the phone to itself, checks the link refuses strangers,
then plays scenes and prints every command the phone sends. Nothing on this computer is controlled.
Usage: python -I tests/fake_laptop.py <phone ip> <folder for screenshots> [controls|ring|buttons|lag|new|offline|extras|answers|still|hands|signals]   (controls: skip the boards; ring: only the inbox and find-vivo, which is LOUD)
Pair the real laptop again afterwards."""
import atexit, os, secrets, socket, ssl, subprocess, sys, threading, time
IP, OUT = sys.argv[1], sys.argv[2]
ADB = os.path.expandvars(r'%LOCALAPPDATA%\Android\Sdk\platform-tools\adb.exe')
def adb(*a): return subprocess.run([ADB, '-d', *a], capture_output=True, timeout=20).stdout

# Another phone or tablet may be the one on USB. Touch nothing unless it is the phone we were told about.
if f'inet {IP}/' not in adb('shell', 'ip addr show wlan0').decode(errors='replace'): sys.exit(f'STOP: the device on USB is not the phone at {IP}')

def cert(name):
    k, c = os.path.join(OUT, name + '.key'), os.path.join(OUT, name + '.crt')
    subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-keyout', k, '-out', c, '-days', '2', '-subj', '/CN=DeskPip'], check=True, capture_output=True)
    x = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); x.load_cert_chain(c, k)
    return x, ssl.PEM_cert_to_DER_cert(open(c).read())

def dial(ctx):
    for _ in range(20):
        try:
            s = socket.create_connection((IP, 47615), 3); s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1); s.settimeout(6)
            return ctx.wrap_socket(s, server_side=True)
        except (ConnectionRefusedError, socket.timeout): time.sleep(.5)

# The phone's own list steps aside, so made-up changes never reach the real laptop and real ones never come here.
KEEP = "cd /data/data/com.deskpip.phone/files; "
def own(cmd):
    adb('shell', 'am force-stop com.deskpip.phone'); adb('shell', f"run-as com.deskpip.phone sh -c '{KEEP}{cmd}'")
own('[ -f keep.real ] || { [ -f keep ] && cat keep > keep.real; }; rm -f keep')
atexit.register(lambda: (own('rm -f keep; [ -f keep.real ] && cat keep.real > keep && rm keep.real'), adb('shell', 'am start -n com.deskpip.phone/.Main --ez ring true')))
adb('shell', 'am start -n com.deskpip.phone/.Main --ez ring true'); time.sleep(2)
good, der = cert('good'); bad, _ = cert('bad'); token = secrets.token_hex(32)
f = os.path.join(OUT, 'pair'); open(f, 'w', newline='').write(token + '\n' + der.hex() + '\n')
adb('push', f, '/data/local/tmp/pipfake'); adb('shell', 'chmod 644 /data/local/tmp/pipfake')
r = adb('shell', "run-as com.deskpip.phone sh -c 'mkdir -p files; cat /data/local/tmp/pipfake > files/pair && echo PAIRED'; rm /data/local/tmp/pipfake")
os.remove(f); assert b'PAIRED' in r, r
time.sleep(1)

try: s = dial(bad); got = s.recv(200)
except (ssl.SSLError, OSError) as e: got = b''; print('ok   stranger refused:', type(e).__name__)
assert token.encode() not in got, 'the phone gave its token to a stranger'

s = dial(good); got = b''
while b'\n' not in got: got += s.recv(200)
assert got.split(b'\n')[0].decode() == token; print('ok   paired laptop accepted,', s.version(), s.cipher()[0])

state, log, pen = '', [], threading.Lock()      # one writer at a time, or the encrypted stream breaks
def scene(clock='14:20', hour=14, cpu=34, mem=61, bat=72, plug=0, lock=0, focus='25:00\t0\t0', extra=''):
    global state
    state = f'begin\nclock\t{clock}\tThu 24 Dec\t{hour}\nsys\t{cpu}\t{mem}\t{bat}\t{plug}\t{lock}\nfocus\t{focus}\n{extra}end\n'
def push():
    while True:
        try:
            with pen: s.sendall(state.encode())
        except OSError: return
        time.sleep(.5)
def pull():
    rest = ''
    while True:
        try: d = s.recv(65536)
        except TimeoutError: continue
        except OSError: return
        if not d: return
        *lines, rest = (rest + d.decode()).split('\n')
        log.extend((time.time(), l) for l in lines if l and l != 'ping')
NOW = int(time.time()) - time.timezone
TODOS = f'now\t{NOW}\nboot\tb1\nopen\t9\ntodos\n' + ''.join(f'todo\tid{i}\t{int(i == 8)}\t{b and NOW + b}\t{t}\n' for i, (b, t) in enumerate([
    (-60, 'Send the invoice to the printer'), (7300, 'Review the landing page copy before Friday'), (86000, 'Book train tickets'), (0, 'Back up photos'), (0, 'Water the plants'),
    (0, 'Call the bank'), (0, 'Read chapter four'), (0, 'Fix the garage light'), (0, 'Buy milk'), (0, 'Plan the week')]))
AG = 'agent\twork\t0\tRocketLab\nagent\twait\t3\tShopfront\nagent\tdone\t42\tNotes App With A Long Name\nagent\tquiet\t130\tOldThing\n'
MUSIC = 'music\t1\tNight Drive - The Paper Boats\n'
scene(extra=AG.replace('wait', 'done') + TODOS + MUSIC)
threading.Thread(target=push, daemon=True).start(); threading.Thread(target=pull, daemon=True).start()

def shot(n):
    open(os.path.join(OUT, n + '.png'), 'wb').write(adb('exec-out', 'screencap', '-p'))
def front():
    """Never touch the phone unless Pip is what would be touched."""
    f = [l for l in adb('shell', 'dumpsys window windows').decode(errors='replace').splitlines() if 'mCurrentFocus' in l]
    if not f or 'com.deskpip.phone/' not in f[0]: sys.exit(f'STOP: Pip is not in front, no more taps sent: {f}')
def tap(x, y): front(); adb('shell', f'input tap {x} {y}')
def swipe(*a): front(); adb('shell', 'input swipe ' + ' '.join(map(str, a)))
def home(): front(); adb('shell', 'input keyevent 4'); time.sleep(.9)      # not a tap: other apps' pop-ups slide in over the house button
def fps(n):
    """Real frame times from the display, not the app's own claim."""
    adb('shell', 'dumpsys SurfaceFlinger --latency-clear'); time.sleep(2)
    t = [int(l.split()[1]) for l in adb('shell', 'dumpsys SurfaceFlinger --latency SurfaceView').decode().splitlines()[1:] if len(l.split()) == 3]
    t = [x for x in t if 0 < x < 1 << 62]; d = sorted((b - a) / 1e6 for a, b in zip(t, t[1:]))
    if d: print(f'{n:<11} {1000 * len(d) / sum(d):.0f} fps, slowest 5% {d[int(len(d) * .95)]:.0f} ms')
def said(): r = [l for _, l in log]; log.clear(); return r

adb('shell', 'input keyevent 224'); adb('shell', 'am start -n com.deskpip.phone/.Main --ez ring true')
time.sleep(6); front(); shot('1-building')
if sys.argv[3:] == ['offline']:
    row = lambda i: 111 + 55 * i
    B = 'brief\t77\nb\ts\tEmail\t\nb\tm\tNorthwind Bank\t501\nb\td\tYour statement is ready\nb\tm\tDev\t502\nb\td\tCan you look at the landing page before Friday?\n'
    scene(extra=TODOS + B); time.sleep(2); said(); s.close(); time.sleep(3); shot('30-offline')
    tap(440, 190); time.sleep(2.5); shot('31-study'); tap(300, row(0)); time.sleep(1.5); tap(510, 320); tap(636, 257); time.sleep(.6); shot('32-writing'); tap(787, 450); time.sleep(1)
    tap(300, row(2)); time.sleep(.6); front(); adb('shell', 'input', 'swipe', '300', str(row(2)), '300', str(row(2)), '800'); time.sleep(1.2); shot('33-edit'); tap(510, 320); tap(787, 450); time.sleep(2.5); shot('34-after'); home()
    tap(440, 350); time.sleep(1.5); tap(300, row(0)); time.sleep(3); shot('35-timer'); home()
    tap(700, 190); time.sleep(1.5); tap(300, row(0)); time.sleep(2.5); tap(500, row(1)); time.sleep(2); shot('36-mail'); home()
    s = dial(good); s.recv(200); threading.Thread(target=push, daemon=True).start(); threading.Thread(target=pull, daemon=True).start(); time.sleep(2)
    ops = said(); print('\n'.join(repr(o) for o in ops)); ids = [o.split('\t')[1] for o in ops if o.startswith('op')]
    scene(extra=TODOS + ''.join(f'did\t{i}\n' for i in ids)); time.sleep(7); print('sent again after confirming:', [o for o in said() if o.startswith('op')]); shot('37-back'); sys.exit()
if sys.argv[3:] == ['extras']:
    import base64, hashlib
    row = lambda i: 111 + 55 * i
    scene(extra=TODOS); time.sleep(1); shot('40-hint'); said()
    tap(440, 190); time.sleep(2.5); shot('41-study'); tap(340, 44); time.sleep(1.5); tap(510, 320); tap(636, 257); time.sleep(.5); shot('42-note'); tap(787, 450); time.sleep(1); print('note       ', said()); home()
    tap(400, 40); time.sleep(2.5); shot('43-roof'); said()
    for i in (3, 4, 5, 6): tap(300, row(i)); time.sleep(.5); print('roof', i, '    ', said())
    swipe(700, 300, 200, 300, 150); time.sleep(2.5); shot('44-roof2'); tap(300, row(0)); time.sleep(.5); print('clip get   ', said())
    scene(extra=TODOS + 'clip\t5\t1\tline one\\nline two\n'); time.sleep(1.5); shot('45-copied'); tap(300, row(1)); time.sleep(1); print('clip put   ', said()); home()
    tap(700, 350); time.sleep(1.5); shot('46-pad'); tap(620, 44); time.sleep(1); shot('47-slides'); said()
    for n, x, y in (('next', 600, 300), ('back', 140, 300), ('start', 490, 44), ('black', 620, 44)): tap(x, y); time.sleep(.3); print(f'{n:<11}', said())
    tap(760, 44); time.sleep(.5); home(); said()
    C = 'call\tAsha Example\tWhatsApp call\n'
    scene(extra=TODOS + C); time.sleep(1.5); shot('48-call'); tap(640, 420); time.sleep(.4); print('answer     ', said()); shot('49-after-answer')
    scene(extra=TODOS); time.sleep(1.2); scene(extra=TODOS + C); time.sleep(1.2); tap(200, 420); time.sleep(.4); print('decline    ', said())
    scene(extra=TODOS); time.sleep(1.2); scene(extra=TODOS + C); time.sleep(1.2); tap(400, 150); time.sleep(.4); print('hide       ', said()); scene(extra=TODOS); time.sleep(1)
    blob = b'\xff\xd8' + secrets.token_bytes(1500000); f = os.path.join(OUT, 'fake.jpg'); open(f, 'wb').write(blob)      # made up: no real picture is taken
    adb('push', f, '/data/local/tmp/pipscan'); adb('shell', "chmod 644 /data/local/tmp/pipscan; run-as com.deskpip.phone sh -c 'cat /data/local/tmp/pipscan > files/x.part; mv files/x.part files/scan-7-1.jpg'; rm /data/local/tmp/pipscan"); os.remove(f)
    t = time.time(); L = []
    while time.time() - t < 25 and not any(l.startswith('scanned') for l in L): time.sleep(.2); L += said()
    got = b''.join(base64.b64decode(l[5:]) for l in L if l.startswith('part\t'))
    print('scan       ', [l for l in L if not l.startswith('part')], 'whole:', hashlib.sha256(got).digest() == hashlib.sha256(blob).digest(), f'{time.time() - t:.1f} s')
    scene(extra=TODOS + 'got\t7\n'); time.sleep(1.2); shot('50-got'); print('still kept ', adb('shell', "run-as com.deskpip.phone ls files").decode().split()); sys.exit()
if sys.argv[3:] == ['answers']:
    # A slow answer from Pip, and browser tabs as sounds. Talking opens the phone's microphone; its sound is dropped here.
    W = TODOS + 'wispr\n'
    def ask(turn): tap(796, 40); time.sleep(.6); scene(extra=W + f'mic\nsaid\t{turn - 1}\t1\n'); time.sleep(1); tap(600, 420); time.sleep(.4); scene(extra=W + f'said\t{turn}\t1\nreply\t\t1\t{turn}\n')
    scene(extra=W); time.sleep(1.2); ask(1); time.sleep(1.5); shot('70-thinking'); time.sleep(26); scene(extra=W + 'said\t1\t1\nreply\tAdded today (2): Physics lab, Ideas for March.\t0\t1\n'); time.sleep(1.5); shot('71-answer'); tap(400, 240); time.sleep(.6)
    ask(2); scene(extra=W + 'said\t2\t1\nreply\t\t0\t2\n'); time.sleep(1.5); shot('72-done'); tap(400, 240); time.sleep(.6)
    N = W + ''.join(f'sound\t{2147483648 + i}\t{n}\t0\n' for i, n in [(612569656, 'Spotify'), (612569657, 'Google Meet'), (612569658, 'YouTube')])
    scene(extra=N); time.sleep(1); tap(440, 350); time.sleep(2.5); tap(600, 221); time.sleep(2.5); shot('73-tabs'); said(); tap(600, 111); time.sleep(.5); print('bring here ', [l for l in said() if l.startswith('ear')])
    scene(extra=N + 'earclick\t1\tSpotify\n'); time.sleep(1.5); shot('74-click'); home(); sys.exit()
if sys.argv[3:] == ['still']:       # the air mouse, with the phone lying still
    scene(extra=TODOS); time.sleep(1)
    tap(700, 350); time.sleep(1.2); tap(366, 44); time.sleep(1.5); said(); time.sleep(7); print('compass    ', [l.strip()[-70:] for l in adb('shell', 'dumpsys sensorservice').decode(errors='replace').splitlines() if 'yas533-mag' in l][:1]); time.sleep(3); L = [l.split('\t') for l in said() if l.startswith('move')]
    print('lying still for 10 s:', len(L), 'moves, ends', (sum(int(l[1]) for l in L), sum(int(l[2]) for l in L)), 'pixels away'); shot('75-air'); sys.exit()
if sys.argv[3:] == ['signals']:     # Claude Code from the phone, with made-up chats
    LN = ''.join(f'line\t{i:08x}-0000-4000-8000-000000000000\t{t}\t{p}\t{m}\t{o}\n' for i, (t, p, m, o) in enumerate([('Rocket landing page', 'RocketLab', 0, 1), ('Fix the checkout total', 'Shopfront', 34, 0), ('Tidy the photo importer', 'Notes App', 190, 0), ('Write the release notes', 'RocketLab', 3000, 0)])) + 'yard\t11\tRocketLab\nyard\t12\tShopfront\n'
    ID = '00000001-0000-4000-8000-000000000000'
    def box(st, door=0, run=1, secs=0, steps=0, files=0, more=''): scene(extra=TODOS + f'box\t{st}\t{door}\t{run}\tFix the checkout total\t{secs}\t{steps}\t{files}\t0\t{ID}\n' + more)
    H = 'halt\tRead cart.ts\nhalt\tSearch roundTotal\nhalt\tEdit cart.ts\n'
    box('idle', run=0); time.sleep(1.5); shot('80-lawn'); said(); tap(300, 462); time.sleep(1); print('look       ', set(l for l in said() if l[:3] == 'box')); box('idle', run=0, more=LN); time.sleep(2.5); shot('81-chats')
    tap(300, 166); time.sleep(1.5); print('chosen     ', [l for l in said() if l[:3] == 'box'][-1:]); box('idle', run=0, more=LN + f'last\t{ID}\tThe total is right now. Two tests still fail:\\n\\n1. cart.test.ts, line 40\\n2. tax.test.ts, line 12\\n\\nShall I fix them?\n'); time.sleep(1); shot('82-chat')
    tap(787, 44); time.sleep(1.5); tap(510, 320); tap(636, 257); time.sleep(.5); shot('83-type'); said(); tap(787, 450); time.sleep(.6); print('sent       ', [l for l in said() if l[:3] == 'box'])
    box('work', secs=48, steps=3, more=H + 'word\tThe rounding happens twice. I will remove the second one.\n'); time.sleep(2); fps('train'); shot('84-working'); swipe(764, 150, 764, 200, 300); time.sleep(.4); print('short pull ', [l for l in said() if l[:3] == 'box' and 'look' not in l]); swipe(764, 150, 764, 330, 500); time.sleep(.4); print('cord       ', [l for l in said() if l[:3] == 'box' and 'look' not in l])
    A = 'ask\t5\ty\tChange a file?\tE:\\\\Work\\\\Shopfront\\\\src\\\\cart.ts\\n\\nOLD\\nconst total = roundTotal(roundTotal(sum));\\n\\nNEW\\nconst total = roundTotal(sum);\n'
    box('held', secs=60, steps=3, more=H + A); time.sleep(1.5); shot('85-held'); tap(748, 420); swipe(748, 280, 748, 330, 300); time.sleep(.3); print('tap, nudge ', [l for l in said() if l[:3] == 'box' and 'look' not in l])
    front(); pp = subprocess.Popen([ADB, '-d', 'shell', 'input swipe 748 280 748 400 2500']); time.sleep(2.3); shot('86-pulling'); pp.wait(); time.sleep(.4); print('pull down  ', [l for l in said() if l[:3] == 'box' and 'look' not in l])
    box('held', secs=60, more=A.replace('ask\t5', 'ask\t6')); time.sleep(1.2); swipe(748, 280, 748, 150, 500); time.sleep(.4); print('push up    ', [l for l in said() if l[:3] == 'box' and 'look' not in l])
    box('held', secs=70, more='ask\t7\tq\tWhich rounding should the shop use?\t\npick\tHalf up\tWhat most shops do\npick\tHalf even\tWhat banks do\npick\tAlways down\tNever overcharges\n'); time.sleep(1.2); shot('87-question'); tap(300, 290); time.sleep(.4); print('pick       ', [l for l in said() if l[:3] == 'box' and 'look' not in l])
    box('done', secs=252, steps=9, files=2, more=H + 'word\tFixed. The total was rounded twice.\\n\\nBoth tests pass now. I changed cart.ts and tax.ts.\n'); time.sleep(1.5); shot('88-ticket')
    box('held', secs=60, more=A.replace('ask\t5', 'ask\t8')); time.sleep(.6); home(); time.sleep(1); shot('89-lawn-held'); box('idle', door=1); time.sleep(.6); tap(300, 462); time.sleep(1.5); said()
    for x, y in ((317, 210), (427, 210), (537, 210), (317, 280)): tap(x, y)
    shot('90-pin'); tap(537, 430); time.sleep(.4); print('pin        ', [l for l in said() if l[:3] == 'box']); sys.exit()
if sys.argv[3:] == ['hands']:
    # Voice, sound, air mouse, garage, workshop. Talking opens the phone's microphone; its sound is only counted here.
    X = AG.replace('wait', 'work') + 'job\tChatGPT\tANSWERING\t1\tnow\njob\tNode\tSERVING\t2\t:5173\n'
    scene(extra=X); time.sleep(1); said(); tap(140, 190); time.sleep(3); shot('60-workshop'); print('look       ', set(said())); home()
    W = X + 'wispr\n'; scene(extra=W); time.sleep(1.2); said(); tap(796, 40); time.sleep(.6); L = said(); print('talk       ', [l for l in L if not l.startswith('pcm')])
    scene(extra=W + 'mic\n'); time.sleep(6); shot('61-listening'); L = said(); print('still on after 6 s of silence:', 'mic\t0' not in L, 'pcm lines', sum(l.startswith('pcm') for l in L))
    tap(600, 420); time.sleep(.7); print('send       ', [l for l in said() if not l.startswith('pcm')]); scene(extra=W); time.sleep(.8); shot('62-sending')
    scene(extra=W + 'said\t1\t1\nreply\tOpening Notion.\n'); time.sleep(1.3); shot('63-sent'); tap(400, 240); time.sleep(.6); said()
    tap(796, 40); time.sleep(.6); scene(extra=W + 'mic\nsaid\t1\t1\n'); time.sleep(1); said(); tap(140, 420); time.sleep(.6); print('throw away ', [l for l in said() if not l.startswith('pcm')]); scene(extra=W + 'said\t1\t1\n'); time.sleep(.8)
    tap(796, 40); time.sleep(.5); scene(extra=W + 'mic\nsaid\t1\t1\n'); time.sleep(.8); tap(600, 420); time.sleep(.5); scene(extra=W + 'said\t2\t0\n'); time.sleep(1.2); shot('64-failed'); tap(400, 240); time.sleep(.6); said()
    import base64
    N = 'sound\t11\tMusic Player\t%d\nsound\t12\tBrowser\t0\n'; scene(extra=N % 0); time.sleep(1); tap(440, 350); time.sleep(2.5); shot('65-den'); tap(600, 221); time.sleep(2.5); shot('66-sound'); said()
    tap(600, 111); time.sleep(.5); print('bring here ', [l for l in said() if l.startswith('ear')]); scene(extra=N % 1); quiet = ('aud\t' + base64.b64encode(bytes(3840)).decode() + '\n').encode(); t0 = time.time()
    for i in range(250):
        with pen: s.sendall(quiet)
        time.sleep(max(0, t0 + i * .02 - time.time()))
        if i == 150: print('playing    ', [l.strip()[:90] for l in adb('shell', 'dumpsys media.audio_flinger').decode(errors='replace').splitlines() if '48000' in l][:3]); shot('67-here')
    tap(600, 111); time.sleep(.4); print('send back  ', [l for l in said() if l.startswith('ear')]); scene(extra=N % 0); time.sleep(4); home()
    tap(700, 350); time.sleep(1.2); tap(366, 44); time.sleep(1); said(); time.sleep(3); L = said(); print('air at rest', L[:4], len(L)); tap(700, 360); time.sleep(.3); print('left       ', [l for l in said() if l[0] == 'b']); tap(700, 120); time.sleep(.3); print('right      ', [l for l in said() if l[0] == 'b'])
    swipe(200, 240, 400, 240, 500); time.sleep(.3); L = said(); print('scroll     ', sum(int(l.split('\t')[1]) for l in L if l.startswith('scroll')), 'moves meanwhile', sum(l.startswith('move') for l in L)); home(); home()
    tap(140, 350); time.sleep(1); tap(780, 44); time.sleep(.4); tap(160, 44); time.sleep(.3); tap(320, 44); time.sleep(.3); tap(460, 44); time.sleep(.3); shot('68-setup'); swipe(734, 289, 640, 320, 500); time.sleep(.3); tap(790, 44); time.sleep(.5); said()
    swipe(427, 170, 530, 270, 700); time.sleep(.1); L = [l.split('\t') for l in said() if l.startswith('wheel')]; print('touch steer', 'most', max(int(l[1]) for l in L), 'parts', len(L[0])); time.sleep(1); print('sprang back', said()[-1:]); shot('69-garage')
    front(); adb('shell', 'input swipe 120 182 120 182 400'); time.sleep(.2); print('handbrake  ', any(l.startswith('wheel') and l.endswith('\t1') for l in said())); home(); sys.exit()
if sys.argv[3:] == ['new']:
    B = ''.join(f'b\t{k}\t{t}\n' for k, t in [('s', 'WhatsApp'), ('h', 'Asha'), ('d', '3 messages'), ('h', 'Weekend football'), ('d', '1 message'), ('s', 'Email'),
        ('h', 'Northwind Bank'), ('d', 'Your statement for December is ready to view online'), ('h', 'Dev'), ('d', 'Can you look at the landing page before Friday?'),
        ('s', 'Tech today'), ('h', 'A very small open model now runs on ten year old phones'), ('d', 'Hacker News')])
    P = 'post\t4\t0\t0\t2\t09:12\n'
    scene(extra=AG.replace('wait', 'work') + TODOS + P); time.sleep(1); scene(extra=AG.replace('wait', 'work') + TODOS + P + 'brief\t77\n' + B)
    time.sleep(1.5); shot('20-bubble'); tap(210, 105); time.sleep(.5); shot('21-filling'); time.sleep(3); shot('22-briefing'); swipe(700, 300, 200, 300, 150); time.sleep(3); shot('23-page2'); home()
    said(); tap(700, 350); time.sleep(1); adb('logcat', '-c'); swipe(250, 250, 550, 330, 1000); swipe(550, 330, 250, 250, 1000); time.sleep(.3)
    import re; v = sorted(int(x) / 1000 for x in re.findall(r'lag (\d+)', adb('logcat', '-d', '-s', 'PipLink').decode(errors='replace')))
    if v: print(f'finger to sent: {len(v)} sends, median {v[len(v)//2]:.1f} ms, worst 5% {v[int(len(v)*.95)]:.1f} ms, max {v[-1]:.1f} ms')
    said(); tap(750, 44); time.sleep(2); shot('24-keyboard'); front(); tap(284, 44); tap(135, 44); time.sleep(.5); print('ctrl, esc  ', said())
    for x, y in ((510, 320), (636, 257), (425, 450), (787, 385), (787, 450)): tap(x, y)
    time.sleep(.5); print('h i space backspace enter:', said()); tap(284, 44); tap(284, 320); time.sleep(.4); print('ctrl d     ', said())
    tap(800, 44); time.sleep(1); shot('25-hidden'); home(); sys.exit()
if sys.argv[3:] == ['lag']:
    scene(extra='post\t3\t1\t0\t4\t09:12\n'); tap(700, 190); time.sleep(3); shot('17-lag'); log.clear()
    for i in range(10):
        n = len(log); tap(300, 385); t = time.time(); time.sleep(1.2)
        print('tap', i, [f'{(w - t) * 1000:.0f} ms {l}' for w, l in log[n:]])
    home(); tap(700, 350); time.sleep(1); log.clear(); swipe(200, 200, 650, 400, 3000); time.sleep(.5)
    d = sorted((b[0] - a[0]) * 1000 for a, b in zip(log, log[1:])); print(f'3 s swipe: {len(log)} updates, gap median {d[len(d)//2]:.0f} ms, worst 5% {d[int(len(d)*.95)]:.0f} ms, max {d[-1]:.0f} ms'); home(); sys.exit()
if sys.argv[3:] == ['buttons']:
    scene(extra='post\t3\t1\t0\t4\t09:12\n')
    for room, at in (('roof', (400, 40)), ('post', (700, 190))):
        tap(*at); time.sleep(3); said()
        for y in (275, 330, 385): tap(300, y); time.sleep(1); print(room, y, said())
        home()
    sys.exit()
if sys.argv[3:] == ['ring']:
    P = 'post\t3\t1\t0\t4\t09:12\n'
    scene(extra=AG.replace('wait', 'work') + TODOS + P); tap(700, 190); time.sleep(3); shot('12-post'); tap(300, 385); time.sleep(.4); print('brief tap  ', said()); home()
    tap(400, 40); time.sleep(3); shot('13-roof'); home()
    keep = state; state = keep.replace('end\n', 'ring\nend\n'); time.sleep(.5); state = keep; time.sleep(1.5); shot('14-ringing')
    print('vibrator/bell on:', b'STREAM_ALARM' in adb('shell', 'dumpsys media.audio_flinger') or 'see shot'); tap(400, 240); time.sleep(1); shot('15-after')
    adb('shell', 'input keyevent 3'); time.sleep(1.5); state = keep.replace('end\n', 'ring\nend\n'); time.sleep(.5); state = keep; time.sleep(3); shot('16-ring-from-home-screen'); tap(400, 240)
    print('alive      ', b'deskpip' in adb('shell', 'ps')); sys.exit()
scene('19:05', 19, 91, 88, 14, extra=AG + TODOS); time.sleep(2.5); fps('house'); shot('2-needs-you')
def boards():
    global state
    tap(140, 190); time.sleep(.35); shot('3-flying-in'); time.sleep(2.5); shot('4-workshop'); home()
    said(); tap(440, 190); time.sleep(3); shot('5-study'); tap(300, 120); time.sleep(.3); print('study tap  ', said())
    swipe(700, 300, 200, 300, 150); time.sleep(2.5); shot('6-study-page2'); home()
    scene('14:20', 14, focus='18:42\t1\t1', extra=MUSIC); tap(440, 350); time.sleep(3); shot('7-den'); tap(300, 330); time.sleep(.3); print('den tap    ', said()); home()
    tap(400, 40); time.sleep(3); shot('8-roof'); home()
if len(sys.argv) < 4: boards()
tap(700, 350); time.sleep(1.5); fps('trackpad'); shot('9-trackpad'); said(); swipe(300, 250, 500, 300, 300); time.sleep(.3)
m = [l.split('\t') for l in said()]; print('swipe      ', len(m), 'moves, total', sum(int(a[1]) for a in m if a[0] == 'move'), sum(int(a[2]) for a in m if a[0] == 'move'))
tap(500, 300); time.sleep(.4); print('tap        ', said()); home()
tap(140, 350); time.sleep(1.5); fps('garage'); shot('10-garage'); w = said(); print('wheel      ', len(w), w[-1:]); home(); time.sleep(.3); said(); time.sleep(.5); print('after leave', said())
scene('23:40', 23, lock=1, extra='open\t9\n'); time.sleep(7); shot('11-night')
print('memory KB  ', [l.split() for l in adb('shell', 'dumpsys meminfo com.deskpip.phone').decode().splitlines() if 'TOTAL' in l][0][:2])
print('cpu        ', [l.strip() for l in adb('shell', 'top -n 1 -d 3 -m 6').decode().splitlines() if 'deskpip' in l])
