"""Reads the meshes of an OpenBVE B3D or CSV object: vertices (with the file's own transforms applied), faces, the
texture and its coordinates, the colour. meshes(path) -> [{'v': [(x,y,z)], 'f': [[i,...]], 'tex': str, 'uv': {i: (u,v)},
'color': str}]. Run as `b3dmesh.py model texture-name` to list a texture's vertices."""
import re,sys
# CSV's command names for the B3D ones
CSV={'createmeshbuilder':'[meshbuilder]','addvertex':'vertex','addface':'face','addface2':'face2','loadtexture':'load',
     'settexturecoordinates':'coordinates','setcolor':'color'}
def meshes(path):
    cur=None; out=[]
    for raw in open(path,encoding='latin-1'):
        l=raw.split(';')[0].strip()
        if not l: continue
        low=l.lower()
        first=re.split(r'[ ,]',low,1)[0]
        if first=='createmeshbuilder': low='[meshbuilder]'
        if low.startswith('[meshbuilder]'):
            cur={'v':[],'f':[],'tex':None,'uv':{},'color':None}; out.append(cur); continue
        if cur is None: continue
        if low.startswith('[texture]') or low.startswith('[face'): continue
        m=re.match(r'([A-Za-z0-9]+)\s*[ ,]?\s*(.*)',l)
        if not m: continue
        k=m.group(1).lower(); rest=m.group(2)
        k=CSV.get(k,k)
        args=[a.strip() for a in re.split(r',',rest)]
        if k in('vertex','vector'):
            cur['v'].append(tuple(float(a) for a in args[:3]))
        elif k in('face','face2'):
            cur['f'].append([int(a) for a in args if a])
        elif k=='load':
            cur['tex']=rest.split(',')[0].strip()
        elif k=='coordinates':
            cur['uv'][int(args[0])]=(float(args[1]),float(args[2]))
        elif k=='color':
            cur['color']=rest
        elif k in('mirror','mirrorall'):
            # (a number other than 0 mirrors that direction)
            side=[-1.0 if a and float(a)!=0 else 1.0 for a in (args+['','',''])[:3]]
            for m in [cur]+(out[:-1] if k=='mirrorall' else []):
                m['v']=[(x*side[0],y*side[1],z*side[2]) for x,y,z in m['v']]
        elif k in('translate','translateall','scale','scaleall','rotate','rotateall'):
            nums=[float(a) if a else 0.0 for a in args]
            while len(nums)<4: nums.append(0.0)
            targets=[cur]+(out[:-1] if k.endswith('all') else [])
            for m in targets:
                m['v']=[xf(k.replace('all',''),v,nums) for v in m['v']]
    return out
import math
def xf(k,v,n):
    x,y,z=v
    if k=='translate': return (x+n[0],y+n[1],z+n[2])
    if k=='scale': return (x*(n[0] or 1.0),y*(n[1] or 1.0),z*(n[2] or 1.0))
    # rotate: OpenBVE's Vector3.Rotate(direction, cos, sin), angle in degrees
    d=[n[0],n[1],n[2]]; t=sum(a*a for a in d)
    if t==0: d=[1.0,0,0]; t=1.0
    if n[3]==0: return v
    d=[a/math.sqrt(t) for a in d]; ang=math.radians(n[3]); c=math.cos(ang); s=math.sin(ang); cc=1-c
    nx=(c+cc*d[0]*d[0])*x+(cc*d[0]*d[1]-s*d[2])*y+(cc*d[0]*d[2]+s*d[1])*z
    ny=(c+cc*d[1]*d[1])*y+(cc*d[0]*d[1]+s*d[2])*x+(cc*d[1]*d[2]-s*d[0])*z
    nz=(c+cc*d[2]*d[2])*z+(cc*d[0]*d[2]-s*d[1])*x+(cc*d[1]*d[2]+s*d[0])*y
    return (nx,ny,nz)
if __name__=='__main__':
    want=sys.argv[2].lower()
    for i,m in enumerate(meshes(sys.argv[1])):
        if m['tex'] and want in m['tex'].lower():
            print('mesh',i,m['tex'],len(m['v']),'verts',len(m['f']),'faces')
            for j,v in enumerate(m['v']):
                print('  v',j,v,m['uv'].get(j))
