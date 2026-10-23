"""Read the real Luban inventory and prefab collider bounds; no Unity needed.

The output is test input, not an alternate implementation of the layout planner.
"""
from pathlib import Path
import hashlib
import itertools
import json
import math
import re
import struct
import sys

ROOT = Path(__file__).resolve().parents[2]

class Reader:
    def __init__(self, path): self.data, self.offset = path.read_bytes(), 0
    def integer(self):
        h = self.data[self.offset]; self.offset += 1
        size, mask = (0, 127) if h < 128 else ((1, 63) if h < 192 else ((2,31) if h < 224 else ((3,15) if h < 240 else (4,0))))
        value = h & mask
        for _ in range(size): value = (value << 8) | self.data[self.offset]; self.offset += 1
        return value
    def number(self):
        value = struct.unpack_from('<f', self.data, self.offset)[0]; self.offset += 4; return value
    def string(self):
        n = self.integer(); value = self.data[self.offset:self.offset+n].decode('utf-8'); self.offset += n; return value
    def vector(self): return [self.number() for _ in range(3)]

def inventory():
    r = Reader(ROOT / 'Assets/AssetRaw/Configs/bytes/tbproductslist.bytes')
    products = []
    for _ in range(r.integer()):
        products.append(dict(id=r.integer(), group=r.integer(), name=r.string(), prefab=r.string(), position=r.vector(), rotation=r.vector(), price=r.number()))
    assert r.offset == len(r.data)
    return products

def reviewed_safety_baseline(products):
    # Independent authoring expectation, not a layout implementation. Keep raw
    # input poses for signature checks and verify the C# correction against this.
    by_id = {p['id']: p for p in products}
    for p in products:
        p['authoredPosition'] = p['position'][:]
        p['authoredRotation'] = p['rotation'][:]
    front, back = by_id[131], by_id[132]
    assert front['prefab'] == back['prefab'] and front['name'] == back['name'] == 'LeShiD_yuanwei (1)'
    back['position'][1] = front['position'][1]
    back['rotation'] = front['rotation'][:]

def vector(text, name):
    m = re.search(re.escape(name) + r': \{x: ([^,]+), y: ([^,]+), z: ([^}]+)\}', text)
    assert m, name
    return [float(v) for v in m.groups()]

def rotate(v, euler):
    # Unity Quaternion.Euler is Z then X then Y, all original scales are retained.
    x,y,z = v
    rz,rx,ry = [math.radians(euler[a]) for a in (2,0,1)]
    x,y = x*math.cos(rz)-y*math.sin(rz), x*math.sin(rz)+y*math.cos(rz)
    y,z = y*math.cos(rx)-z*math.sin(rx), y*math.sin(rx)+z*math.cos(rx)
    return [x*math.cos(ry)+z*math.sin(ry), y, -x*math.sin(ry)+z*math.cos(ry)]

def geometry(products):
    base = ROOT / 'Assets/AssetRaw/Actor/Products'
    guids = {}
    for path in base.rglob('*.asset.meta'):
        guid = re.search(r'^guid: (\w+)',path.read_text(),re.M).group(1)
        guids[guid] = Path(str(path)[:-5])
    dependencies = {}
    for product in products:
        path = ROOT / product['prefab']; text = path.read_text(encoding='utf-8-sig')
        dependencies[product['prefab']] = hashlib.sha256(path.read_bytes()).hexdigest()
        sections = re.split(r'^--- !u!', text, flags=re.M)
        root = next(s for s in sections if s.startswith('4 &') and 'm_Father: {fileID: 0}' in s)
        root_go = re.search(r'm_GameObject: \{fileID: (\d+)\}', root).group(1)
        scale = vector(root, 'm_LocalScale')
        colliders = [s for s in sections if s.startswith(('64 &','65 &','135 &','136 &')) and 'm_IsTrigger: 0' in s]
        assert colliders and all('m_GameObject: {fileID: '+root_go+'}' in s for s in colliders), path
        points=[]
        for collider in colliders:
            if collider.startswith('64 &'):
                guid = re.search(r'm_Mesh: \{fileID: \d+, guid: (\w+)', collider).group(1)
                mesh_path = guids[guid]; mesh_text=mesh_path.read_text()
                bounds=mesh_text.split('m_LocalAABB:',1)[1]
                center, extents = vector(bounds,'m_Center'),vector(bounds,'m_Extent')
                dependencies[str(mesh_path.relative_to(ROOT)).replace('\\','/')] = hashlib.sha256(mesh_path.read_bytes()).hexdigest()
            elif collider.startswith('65 &'):
                center=vector(collider,'m_Center'); extents=[v/2 for v in vector(collider,'m_Size')]
            else: raise AssertionError('Unsupported collider: '+str(path))
            for signs in itertools.product((-1,1),repeat=3):
                point=[(center[a]+signs[a]*extents[a])*scale[a] for a in range(3)]
                points.append(rotate(point,product['rotation']))
        product['minOffset']=[min(p[a] for p in points) for a in range(3)]
        product['maxOffset']=[max(p[a] for p in points) for a in range(3)]
        product['scale']=scale
    return dependencies

def shelf_supports(dependencies):
    scene_path=ROOT/'Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity'
    prefab_path=ROOT/'Assets/AssetRaw/Scenes/Supermarket/Prefabs/Furniture/Shelf_kicg9f.prefab'
    scene=scene_path.read_text(encoding='utf-8-sig'); prefab=prefab_path.read_text(encoding='utf-8-sig')
    for path in (scene_path,prefab_path):
        dependencies[str(path.relative_to(ROOT)).replace('\\','/')]=hashlib.sha256(path.read_bytes()).hexdigest()
    scene_sections=re.split(r'^--- !u!',scene,flags=re.M)
    prefab_sections=re.split(r'^--- !u!',prefab,flags=re.M)
    def raw_vector(text,key):
        return [float(v.split(':')[1]) for v in re.search(key+r': \{(.+)\}',text).group(1).split(',')]
    def transforms(sections):
        result={}
        for s in sections:
            if not s.startswith('4 &') or 'm_Father:' not in s:continue
            result[re.match(r'4 &(\d+)',s).group(1)]=dict(position=raw_vector(s,'m_LocalPosition'),rotation=raw_vector(s,'m_LocalRotation'),scale=raw_vector(s,'m_LocalScale'),parent=re.search(r'm_Father: \{fileID: (\d+)',s).group(1),go=re.search(r'm_GameObject: \{fileID: (\d+)',s).group(1))
        return result
    def rotate_quaternion(p,q):
        u=q[:3];w=q[3];dot=sum(a*b for a,b in zip(p,u));norm=sum(x*x for x in u)
        cross=[u[1]*p[2]-u[2]*p[1],u[2]*p[0]-u[0]*p[2],u[0]*p[1]-u[1]*p[0]]
        return [2*dot*u[i]+(w*w-norm)*p[i]+2*w*cross[i] for i in range(3)]
    def transform_point(transforms,id,p):
        if id=='0':return p
        t=transforms[id];p=rotate_quaternion([p[i]*t['scale'][i] for i in range(3)],t['rotation'])
        return transform_point(transforms,t['parent'],[p[i]+t['position'][i] for i in range(3)])
    scene_transforms=transforms(scene_sections)
    result=[]
    for instance in scene_sections:
        if not instance.startswith('1001 &') or 'm_SourcePrefab: {fileID: 100100000, guid: aa2a0d13525651b429ef1e12dc3e15f4' not in instance:continue
        local_transforms=transforms(prefab_sections)
        for target,prop,value in re.findall(r'- target: \{fileID: (\d+),[^\n]+\n\s+propertyPath: ([^\n]+)\n\s+value: ([^\n]*)',instance):
            if target not in local_transforms:continue
            for prefix,key in [('m_LocalPosition.','position'),('m_LocalRotation.','rotation'),('m_LocalScale.','scale')]:
                if prop.startswith(prefix):local_transforms[target][key]['xyzw'.index(prop[-1])]=float(value)
        parent=re.search(r'm_TransformParent: \{fileID: (\d+)',instance).group(1)
        boards=[]
        for collider in prefab_sections:
            if not collider.startswith('65 &'):continue
            size=vector(collider,'m_Size');center=vector(collider,'m_Center')
            if size[1]>.3:continue # vertical back wall
            go=re.search(r'm_GameObject: \{fileID: (\d+)',collider).group(1)
            transform=next(key for key,t in local_transforms.items() if t['go']==go)
            points=[]
            for signs in itertools.product((-1,1),repeat=3):
                p=[center[a]+signs[a]*size[a]/2 for a in range(3)]
                points.append(transform_point(scene_transforms,parent,transform_point(local_transforms,transform,p)))
            boards.append(dict(min=[min(p[a] for p in points) for a in range(3)],max=[max(p[a] for p in points) for a in range(3)]))
        boards.sort(key=lambda b:b['max'][1]);assert len(boards)==5
        result.append(boards)
    result.sort(key=lambda boards:boards[0]['min'][0]);assert len(result)==4
    return result

def authored_start_position():
    scene=(ROOT/'Assets/AssetRaw/Scenes/Supermarket/SupermarketForZBLib2.unity').read_text(encoding='utf-8-sig')
    sections=re.split(r'^--- !u!',scene,flags=re.M)
    roots=[section for section in sections if section.startswith('1 &') and re.search(r'^  m_Name: StartPos$',section,re.M)]
    assert len(roots)==1, 'Expected one authored scene StartPos'
    transform_id=re.search(r'component: \{fileID: (\d+)\}',roots[0]).group(1)
    transform=next(section for section in sections if section.startswith('4 &'+transform_id+'\n'))
    assert 'm_Father: {fileID: 0}' in transform, 'StartPos must remain a root transform for this planar-reference audit'
    return vector(transform,'m_LocalPosition')

if __name__=='__main__':
    products=inventory(); reviewed_safety_baseline(products)
    dependencies=geometry(products);shelves=shelf_supports(dependencies)
    output=Path(__file__).with_name('geometry-input.json')
    output.write_text(json.dumps(dict(products=products,dependencies=dependencies,shelves=shelves,startPosition=authored_start_position()),ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print(f'Read {len(products)} products and {len(dependencies)} collider/prefab dependencies')
    bits=lambda x: format(struct.unpack('<I',struct.pack('<f',x))[0], '08x')
    canonical=''.join('|'.join([str(p['id']),p['name'],p['prefab']]+[bits(v) for v in p['authoredPosition']+p['authoredRotation']])+'\n' for p in sorted(products,key=lambda p:p['id']))
    signature=hashlib.sha256(canonical.encode()).hexdigest()
    f=lambda x: format(struct.unpack('<f',struct.pack('<f',x))[0], '.9g')+'f'
    data='        public const string ReviewedBaselineSignature = "'+signature+'";\n'
    data+='        public const string ReviewedGeometrySignature = "'+hashlib.sha256(json.dumps(dependencies,sort_keys=True).encode()).hexdigest()+'";\n'
    data+='        private static readonly float[,] GeometryRows =\n        {\n'
    for p in sorted(products,key=lambda p:p['id']):
        data+='            { '+str(p['id'])+', '+', '.join(f(x) for x in p['minOffset']+p['maxOffset'])+' },\n'
    data+='        };\n'
    data+='        private static readonly Vector3[] ShelfAnchors =\n        {\n'
    for shelf in shelves:
        # Midpoint of the bottom support board, all supports share equal height.
        data+='            new Vector3('+', '.join(f((shelf[0]['min'][a]+shelf[0]['max'][a])/2) for a in range(3))+'),\n'
    data+='        };\n'
    data+='        private static readonly float[,] SupportRows =\n        {\n'
    for shelf in shelves:
        for board in shelf:
            data+='            { '+', '.join(f(v) for v in (board['min'][0],board['min'][2],board['max'][0],board['max'][2]))+' },\n'
    data+='        };\n'
    print('Reviewed rack centers:',[(round((s[0]['min'][0]+s[0]['max'][0])/2,6),round((s[0]['min'][2]+s[0]['max'][2])/2,6)) for s in shelves])
    source=ROOT/'Assets/GameScripts/HotFix/GameLogic/Server/Supermarket/FixedProductLayoutCatalog.cs'
    text=source.read_text(encoding='utf-8')
    marker='        // BEGIN REVIEWED GEOMETRY: generated by Tools/FixedProductLayoutSmoke.\n'
    end='        // END REVIEWED GEOMETRY'
    current=text.split(marker,1)[1].split(end,1)[0]
    if '--write-reviewed-geometry' in sys.argv:
        source.write_text(text.split(marker,1)[0]+marker+data+end+text.split(end,1)[1],encoding='utf-8')
    else:
        assert current==data, 'Reviewed baseline/prefab geometry changed; do not load unreviewed layouts.'
    for row in range(5):
        p=[p for p in products if sum(p['position'][1]>=b for b in [.3,.7,1,1.4])==row]
        print(row,'bottom range',min(x['position'][1]+x['minOffset'][1] for x in p),max(x['position'][1]+x['minOffset'][1] for x in p), 'top',max(x['position'][1]+x['maxOffset'][1] for x in p))
