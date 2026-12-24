"""Tests OpenBVE VR's Setup.exe on small stand-in releases, in a folder of its own: nothing on this PC is installed, no
shortcuts are made and no registry key is written (/noshortcuts), and GitHub isn't asked (OPENBVEVR_FEED).

    python vr-dev/tools/test-setup.py [WORK_FOLDER]

It compiles installers/vr/Setup.cs as versions 1.0.0 and 2.0.0, then: Setup's own checks (/selftest), a silent install, an
update with a file in use, an update, five updates at once, an update cut off half-way, a damaged copy, an uninstall with
the player's own files in the folder, and a Setup that was copied to somebody's Downloads folder."""
import os, re, shutil, stat, subprocess, sys, tempfile, threading, time, zipfile

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
CSC = r'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
R142 = 'R142 Route System Update v1.0.1'
work = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(tempfile.gettempdir(), 'openbvevr-setup-test'))
bad = []


def check(ok, what):
    print(('ok     ' if ok else 'WRONG  ') + what)
    if not ok:
        bad.append(what)


def force(func, path, _):
    os.chmod(path, stat.S_IWRITE)
    func(path)


def compile(source, out, *more):
    subprocess.run([CSC, '-nologo', '-optimize', '-out:' + out, *more, source], check=True)


def release(version):
    """A stand-in release as make-release.sh packs one: the zip, its folder and what each file holds."""
    top = os.path.join(work, 'build', 'OpenBVE-VR-' + version)
    game = os.path.join(top, 'OpenBVE VR')
    names = ['OpenBve.exe', 'OpenBveApi.dll', 'LibRender2.dll', 'TrainManager.dll', r'Data\VrKit\%s\vr.xml' % R142] + [r'Plugins\P%d.dll' % i for i in range(60)]
    for n in names:
        p = os.path.join(game, n)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        if n == 'OpenBve.exe':
            shutil.copy(os.path.join(work, 'game.exe'), p)
        else:
            open(p, 'w').write(n + ' ' + version)
    more = [r'Plugins\Dropped.dll'] if version == '1.0.0' else []
    for n in more:
        open(os.path.join(game, n), 'w').write(n + ' ' + version)
    open(os.path.join(game, 'files.txt'), 'w', newline='').write('\r\n'.join(names + more) + '\r\n')
    text = open(os.path.join(REPO, 'installers', 'vr', 'Setup.cs'), encoding='utf-8-sig').read()
    text = re.sub(r'string Version = "[0-9.]*"', 'string Version = "%s"' % version, text)
    text = re.sub(r'AssemblyVersion\("[0-9.]*"\)', 'AssemblyVersion("%s.0")' % version, text)
    cs = os.path.join(work, 'build', 'Setup-%s.cs' % version)
    open(cs, 'w', encoding='utf-8-sig').write(text)
    compile(cs, os.path.join(top, 'Setup.exe'), '-target:winexe', '-r:System.Windows.Forms.dll', '-r:System.Drawing.dll', '-r:System.IO.Compression.dll', '-r:System.IO.Compression.FileSystem.dll')
    z = os.path.join(work, 'OpenBVE-VR-%s.zip' % version)
    with zipfile.ZipFile(z, 'w', zipfile.ZIP_DEFLATED) as f:
        for root, _, files in os.walk(top):
            for n in files:
                p = os.path.join(root, n)
                f.write(p, os.path.relpath(p, os.path.dirname(top)))
    return top, z, names


def versions(inst, names):
    """How many of the installed files are of each version."""
    n = {}
    for f in names:
        if f == 'OpenBve.exe':
            continue
        p = os.path.join(inst, f)
        v = open(p).read().split(' ')[-1] if os.path.exists(p) else 'missing'
        n[v] = n.get(v, 0) + 1
    return n


def setup(exe, *args, wait=120, env=None):
    e = dict(os.environ, OPENBVEVR_FEED=os.path.join(work, 'feed.json'))
    e.update(env or {})
    return subprocess.run([exe, *args], env=e, timeout=wait).returncode


def gone(path, limit=30):
    """Waits until Setup, which can't delete itself while it runs, has been deleted."""
    end = time.time() + limit
    while os.path.exists(path) and time.time() < end:
        time.sleep(0.1)
    return not os.path.exists(path)


if os.path.isdir(work):
    shutil.rmtree(work, onerror=force)
os.makedirs(os.path.join(work, 'build'))
game = os.path.join(work, 'game.cs')
open(game, 'w').write('class P { static void Main(string[] a) { System.IO.File.WriteAllText(System.AppDomain.CurrentDomain.BaseDirectory + "started.txt", string.Join(" ", a)); } }')
compile(game, os.path.join(work, 'game.exe'), '-target:winexe')
made = {}
both = [threading.Thread(target=lambda v=v: made.__setitem__(v, release(v))) for v in ('1.0.0', '2.0.0')]
for t in both:
    t.start()
for t in both:
    t.join()
one, zip1, names = made['1.0.0']
two, zip2, _ = made['2.0.0']
open(os.path.join(work, 'feed.json'), 'w').write('{"tag_name": "v2.0.0", "body": "news", "assets": [{"browser_download_url": "%s"}]}' % zip2.replace('\\', '\\\\'))

report = os.path.join(work, 'selftest.txt')
code = setup(os.path.join(two, 'Setup.exe'), '/selftest', report)
print(open(report, encoding='utf-8').read().rstrip().splitlines()[-1])
check(code == 0, "Setup's own checks (" + report + ')')

trains, routes, inst = (os.path.join(work, x) for x in ('Train', 'Route', 'inst'))
os.makedirs(os.path.join(trains, R142, '3D  cab'))
os.makedirs(routes)
mdc = os.path.join(trains, R142, '3D  cab', 'MDC.png')
open(mdc, 'w').write('picture')
os.chmod(mdc, stat.S_IREAD)
quiet = ['/silent', '/dir=' + inst, '/trains=' + trains, '/routes=' + routes, '/noshortcuts']
check(setup(os.path.join(one, 'Setup.exe'), *quiet) == 0 and versions(inst, names) == {'1.0.0': len(names) - 1}, 'a silent install')
check(setup(os.path.join(one, 'Setup.exe'), *quiet) == 0, 'and once more over it')
check(os.path.exists(os.path.join(inst, 'Data', 'VrKit', R142, 'LeftDoorPanel.png')), "the R142's panel picture is there")
other = os.path.join(work, 'full')
os.makedirs(other)
open(os.path.join(other, 'photo.png'), 'w').write('x')
check(setup(os.path.join(one, 'Setup.exe'), '/silent', '/dir=' + other, '/trains=' + trains, '/routes=' + routes, '/noshortcuts') == 1 and not os.path.exists(os.path.join(other, 'OpenBve.exe')), 'a folder with other files in it is refused')

mine = os.path.join(inst, 'OpenBVE VR Setup.exe')
for name in ('LibRender2.dll', 'OpenBveApi.dll', 'TrainManager.dll'):
    # held open the way a program holds its libraries: readable, not to be moved or replaced
    holder = subprocess.Popen(['powershell', '-NoProfile', '-Command', "$f=[IO.File]::Open('%s','Open','Read','Read'); 'held'; [Console]::In.ReadLine() | Out-Null; $f.Close()" % os.path.join(inst, name)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
    holder.stdout.readline()
    code = setup(mine, '/update', '/yes')
    v = versions(inst, names)
    holder.communicate('\n')
    check(code == 1 and v == {'1.0.0': len(names) - 1} and open(os.path.join(inst, 'version.txt')).read() == '1.0.0', 'an update with %s in use changes nothing (exit %d, %s)' % (name, code, v))
e = dict(os.environ, OPENBVEVR_FEED=os.path.join(work, 'feed.json'))
many = [subprocess.Popen([mine, '/update', '/yes'], env=e) for _ in range(5)]
codes = [p.wait(120) for p in many]
check(versions(inst, names) == {'2.0.0': len(names) - 1} and 0 in codes and open(os.path.join(inst, 'version.txt')).read() == '2.0.0', 'five updates at once: one new version, whole (exits %s, %s)' % (codes, versions(inst, names)))
check(open(mine, 'rb').read() == open(os.path.join(two, 'Setup.exe'), 'rb').read(), "Setup is the new one too")
check(not os.path.exists(os.path.join(inst, 'Plugins', 'Dropped.dll')), "a plugin the new version hasn't any more is gone")

# the power went in the middle of an update: the rest is finished at the next start, which then starts the game
os.makedirs(os.path.join(inst, '_new'))
open(os.path.join(inst, '_new', 'TrainManager.dll'), 'w').write('TrainManager.dll 2.0.0')
open(os.path.join(inst, 'TrainManager.dll'), 'w').write('TrainManager.dll 1.0.0')
open(os.path.join(inst, '_new', '_ready.txt'), 'w').write('2.0.0')
olds = [os.path.join(inst, n) for n in ('notes.old', 'OpenBVE VR Setup.exe.1234.old')]
for o in olds:
    open(o, 'w').write('x')
code = setup(mine, '/launch', '/yes')
started = os.path.join(inst, 'started.txt')
end = time.time() + 10
while not (os.path.exists(started) and open(started).read()) and time.time() < end:
    time.sleep(0.05)
check(code == 0 and versions(inst, names) == {'2.0.0': len(names) - 1} and os.path.exists(started) and open(started).read() == '/vr=1', 'an update cut off half-way is finished at the next start, and the game starts')
check([os.path.exists(o) for o in olds] == [True, False], "its own old Setup is cleared away, the player's notes.old isn't")
os.remove(olds[0])

# a copy that lost its game file (a virus scanner), or holds two versions' files: not started, but put right by the newest release
os.remove(started)
os.remove(os.path.join(inst, 'OpenBve.exe'))
code = setup(mine, '/launch', '/yes')
check(code == 0 and os.path.exists(os.path.join(inst, 'OpenBve.exe')), 'a missing OpenBve.exe is put back at the next start')
open(os.path.join(inst, 'version.txt'), 'w').write('0.0.0')
open(os.path.join(work, 'offline.json'), 'w').write('{}')
if os.path.exists(started):
    os.remove(started)
code = setup(mine, '/launch', '/yes', env={'OPENBVEVR_FEED': os.path.join(work, 'offline.json')})
time.sleep(0.5)
check(code == 1 and not os.path.exists(started), "a mix of two versions isn't started")
check(setup(mine, '/launch', '/yes') == 0 and open(os.path.join(inst, 'version.txt')).read() == '2.0.0', 'and the newest release puts it right')

# Setup copied out of its folder: it finds nothing to start, update or remove there, and leaves everything alone
down = os.path.join(work, 'Downloads')
theirs = {'thesis.old': 'a', r'_old\b.txt': 'b', r'_new\c.txt': 'c', 'version.txt': 'd', 'setup.log': 'e', r'UserData\Settings\f.cfg': 'f', r'empty\sub\.keep': 'g'}
for t, v in theirs.items():
    p = os.path.join(down, t)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    open(p, 'w').write(v)
os.makedirs(os.path.join(down, 'an empty folder'))
copied = shutil.copy(mine, down)
codes = [setup(copied, a, '/yes') for a in ('/launch', '/update', '/uninstall')]
time.sleep(3)
check(codes == [1, 1, 1] and os.path.exists(copied) and os.path.isdir(os.path.join(down, 'an empty folder')) and all(os.path.exists(os.path.join(down, t)) and open(os.path.join(down, t)).read() == v for t, v in theirs.items())
      and sum(len(f) for _, _, f in os.walk(down)) == len(theirs) + 1, 'a Setup copied to another folder starts, updates and removes nothing there (exits %s)' % codes)

theirs = [r'Train\X\train.dat', r'UserData\Other\y.txt', 'photo.png']
for t in theirs:
    p = os.path.join(inst, t)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    open(p, 'w').write('mine')
time.sleep(0.5)
if os.path.exists(started):
    os.remove(started)
holder = subprocess.Popen(['powershell', '-NoProfile', '-Command', "$f=[IO.File]::Open('%s','Open','Read','Read'); 'held'; [Console]::In.ReadLine() | Out-Null; $f.Close()" % os.path.join(inst, 'LibRender2.dll')], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
holder.stdout.readline()
code = setup(mine, '/uninstall', '/yes')
check(code == 1 and versions(inst, names) == {'2.0.0': len(names) - 1} and os.path.exists(os.path.join(inst, 'files.txt')), 'uninstalling with a library in use stops before it deletes anything')
holder.communicate('\n')
code = setup(mine, '/uninstall', '/yes')
gone(mine)
left = sorted(os.path.relpath(os.path.join(r, f), inst) for r, _, fs in os.walk(inst) for f in fs)
check(code == 0 and left == sorted(theirs), "uninstalling leaves the player's own files and nothing else (%s)" % ', '.join(left))
for t in theirs:
    os.remove(os.path.join(inst, t))
shutil.rmtree(inst)
check(setup(os.path.join(two, 'Setup.exe'), *quiet) == 0 and setup(mine, '/uninstall', '/yes') == 0, 'installed and uninstalled again')
check(gone(inst), 'and then the folder is gone')
print('all passed' if not bad else '%d WRONG' % len(bad))
sys.exit(1 if bad else 0)
