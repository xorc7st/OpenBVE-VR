"""What each VR kit's cab is known by (DESIGN 17.49): writes the <Cab part shape> lines of assets/VrKit/*/vr.xml, so a train
in a folder of another name gets the kit made for the same cab. Run it after making a kit or naming another part in one.

  python vr-dev/tools/kit_cab.py "<your OpenBVE Train folder>"           writes them, for the kits whose train is there
  python vr-dev/tools/kit_cab.py "<your OpenBVE Train folder>" --check   only says which are out of date (exit code 1)

The parts are the train's own model files the kit names. A part's shape is what its lines come to without the pictures it
loads (source/OpenBVE/Graphics/VrCabShape.cs, Of). Nothing in a train's folder is written.
"""
import hashlib
import os
import re
import sys
import xml.etree.ElementTree as ET

MODELS = ('.b3d', '.csv', '.x', '.obj')


def shape(file):
    h = hashlib.sha256()
    for line in open(file, 'rb').read().split(b'\n'):
        line = line.strip(b' \t\r')
        if line and line[:1] != b';' and line[:4].lower() != b'load':
            h.update(line + b'\n')
    return h.hexdigest()[:32]


def text(file):
    return open(file, 'rb').read().decode('latin-1')


def models(file, seen):
    """The model files an animated file is made of, and those of the animated files in it."""
    file = os.path.normpath(file)
    if file.lower() in seen or not os.path.isfile(file):
        return
    seen[file.lower()] = file
    if not file.lower().endswith('.animated'):
        return
    section = ''
    for line in text(file).splitlines():
        line = line.split(';')[0].strip()
        if line.startswith('['):
            section = line.lower()
        elif section == '[include]' or re.match(r'(?i)states\s*=', line):
            for name in (line if section == '[include]' else line.split('=', 1)[1]).split(','):
                if name.strip().lower().endswith(MODELS + ('.animated',)):
                    models(os.path.join(os.path.dirname(file), name.strip().replace('\\', '/')), seen)


def parts(train, kit):
    """The train's own files that the kit works on, from the train's folder, in the kit's order."""
    seen = {}
    models(os.path.join(train, 'Panel.animated'), seen)
    for listing in ('extensions.cfg', 'train.xml'):
        if os.path.isfile(os.path.join(train, listing)):
            for name in re.findall(r'(?i)[^<>=\r\n]+\.(?:animated|b3d|csv|x|obj)', text(os.path.join(train, listing))):
                models(os.path.join(train, name.strip().replace('\\', '/')), seen)
    found = []
    for e in ET.parse(kit).getroot().iter():
        for attribute, value in e.attrib.items():
            # (body: the walls behind a window, which aren't the cab)
            if e.tag == 'Cab' or attribute == 'body' or not value.lower().endswith(MODELS):
                continue
            end = '/' + value.replace('\\', '/').lower()
            for file in seen.values():
                part = os.path.relpath(file, train).replace('\\', '/')
                if ('/' + part.lower()).endswith(end) and part not in found:
                    found.append(part)
    return found


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    trains, check, wrong = sys.argv[1], '--check' in sys.argv, 0
    kits = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'assets', 'VrKit')
    for name in sorted(os.listdir(kits)):
        kit, train = os.path.join(kits, name, 'vr.xml'), os.path.join(trains, name)
        if not os.path.isfile(kit):
            continue
        if not os.path.isdir(train):
            print(name + ': that train is not in your folder; left as it is.')
            continue
        lines = ['  <Cab part="%s" shape="%s" />' % (p.replace('&', '&amp;'), shape(os.path.join(train, p))) for p in parts(train, kit)]
        old = open(kit, 'rb').read().decode('utf-8')
        end = '\r\n' if '\r\n' in old else '\n'
        note = '  <!-- What this cab is known by, whatever the train\'s folder is called (vr-dev/tools/kit_cab.py; DESIGN §17.49). -->'
        bare = re.sub(r'(?:[ \t]*<!-- What this cab is known by.*?-->\r?\n)?(?:[ \t]*<Cab part="[^"]*" shape="[^"]*" />\r?\n)+', '', old)
        new = re.sub(r'(<VrCab[^>]*>\r?\n)', lambda m: m.group(1) + end.join([note] + lines) + end, bare, count=1)
        if not lines:
            wrong += 1
            print(name + ': NONE of its parts found.')
        elif new == old:
            print(name + ': up to date (' + str(len(lines)) + ' parts).')
        else:
            wrong += check
            print(name + (': OUT OF DATE.' if check else ': written:'))
            print(end.join(lines))
            if not check:
                open(kit, 'wb').write(new.encode('utf-8'))
    sys.exit(1 if wrong else 0)


if __name__ == '__main__':
    main()
