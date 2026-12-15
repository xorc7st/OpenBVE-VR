"""grid.py PHOTO OUT.png [--step 50] [--crop x0,y0,x1,y1] [--scale 1.5]
Draws a labelled pixel grid over a panel photo, so the positions of its buttons, lamps and keyhole can be read off
(photo pixels: x right, y down, from the top-left corner). With --crop, only that part (labels stay in the whole
photo's pixels), enlarged by --scale."""
import sys, argparse
from PIL import Image, ImageDraw

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('photo'); ap.add_argument('out')
    ap.add_argument('--step', type=int, default=50)
    ap.add_argument('--crop', default=None)
    ap.add_argument('--scale', type=float, default=1.0)
    a = ap.parse_args()
    im = Image.open(a.photo).convert('RGB')
    x0, y0, x1, y1 = (0, 0, im.width, im.height) if not a.crop else [int(v) for v in a.crop.split(',')]
    im = im.crop((x0, y0, x1, y1))
    s = a.scale
    im = im.resize((int(im.width * s), int(im.height * s)), Image.LANCZOS)
    d = ImageDraw.Draw(im)
    step = a.step
    for gx in range((x0 // step) * step, x1 + 1, step):
        if gx < x0: continue
        X = (gx - x0) * s
        major = gx % (step * 2) == 0
        d.line([(X, 0), (X, im.height)], fill=(0, 200, 255) if major else (0, 120, 160), width=1)
        d.text((X + 2, 2), str(gx), fill=(255, 0, 255))
    for gy in range((y0 // step) * step, y1 + 1, step):
        if gy < y0: continue
        Y = (gy - y0) * s
        major = gy % (step * 2) == 0
        d.line([(0, Y), (im.width, Y)], fill=(0, 200, 255) if major else (0, 120, 160), width=1)
        d.text((2, Y + 2), str(gy), fill=(255, 0, 255))
    im.save(a.out)
    print('saved', a.out, im.size)

if __name__ == '__main__':
    main()
