"""Rebuilds the ship designs of SOS2 with the parts of gravships.

The parts that RimWorld, Odyssey and Vanilla Gravship Expanded have too are gone from this fork, so no design may use them:
  ShipHullTile                  -> Substructure (a floor, no building)
  Ship_Beam                     -> gravship hull with a hidden conduit and a hidden heat conduit in it
  Ship_Beam_Unpowered           -> gravship hull
  ShipAirlock                   -> autodoor with a hidden conduit
  ShipAirlockBeam               -> gravship hull with a docking clamp that hangs on it
  Ship_Corner_One...            -> nothing (the game draws the slope), or gravship hull where one closes a room or holds the ship together
  ShipPilotSeatMini             -> copilot console, turned around (its chair is on the other side)
  ShipCapacitorSmall, ShipCapacitor -> gravship capacitors in the same place and next to it, for about the same energy. Batteries if there is no room for one

Run it again after new designs came from upstream (take their version of a file in a merge conflict).
Designs that are converted already do not change.

usage: python ship_designs.py [--check]        --check only reports what would change
"""
import glob
import json
import os
import random
import re
import sys
from xml.sax.saxutils import escape, unescape

HERE = os.path.dirname(os.path.abspath(__file__))
MOD = os.path.normpath(os.path.join(HERE, '..', '..', '..'))
FILES = [os.path.join(MOD, '1.7', 'Defs', 'Misc', 'ShipDefs', '**', '*.xml'), os.path.join(MOD, '1.7', 'ExpansionPatches', 'Odyssey', 'Patches', 'SOS2ShipDefPatches.xml')]

FLOOR = 'Substructure'
HULL = 'GravshipHull'
DOOR = 'Autodoor'
CONDUIT = 'HiddenConduit'
HEAT_CONDUIT = 'HiddenShipHeatConduit'
CLAMP = 'WallShipAirlockBeam'
HULL_STUFF = 'Plasteel'

CORNERS = {'Ship_Corner_One' + n + f: (1, i + 1) for i, n in enumerate(('One', 'Two', 'Three')) for f in ('', 'Flip')}
OLD = {'ShipHullTile', 'Ship_Beam', 'Ship_Beam_Unpowered', 'ShipAirlock', 'ShipAirlockBeam', *CORNERS}

SEAT, CONSOLE = 'ShipPilotSeatMini', 'VGE_CopilotConsole'
CAPACITORS = {'ShipCapacitorSmall': 1000, 'ShipCapacitor': 10000}  # and their energy in Wd
CAPACITOR, CAPACITOR_ENERGY = 'VGE_GravshipCapacitor', 1500
KEEP_FREE = {'ShipSalvageBay', 'ShipShuttleBay', 'ShipShuttleBayLarge', 'ShipHardpoint', 'ShipHardpointExtraMedium', 'ShipHardpointSmall', 'ShipAirlockBeamTile', 'SteamGeyser'}

FACING = ((0, 1), (1, 0), (0, -1), (-1, 0))  # north, east, south, west

# what the converter has to know about a building: size, and "part" (of the ship), "plating", "closed" (wall or door), "conduit", "pipe",
# "solid" (only one of them fits in a cell), "power" (carries power like a conduit), "user" (hangs on the nearest one of those)
with open(os.path.join(HERE, 'design_buildings.json'), encoding='utf-8') as f:
    BUILDINGS = {k: (v[0], v[1], frozenset(v[2:])) for k, v in json.load(f).items()}
BUILDINGS.update({
    'ShipHullTile': (1, 1, frozenset(('part', 'plating'))),
    'Ship_Beam': (1, 1, frozenset(('part', 'closed'))),
    'Ship_Beam_Unpowered': (1, 1, frozenset(('part', 'closed'))),
    'ShipAirlock': (1, 1, frozenset(('part', 'closed'))),
    'ShipAirlockBeam': (1, 1, frozenset(('part', 'closed'))),
})
BUILDINGS.update({
    'ShipPilotSeatMini': (3, 1, frozenset(('solid', 'power'))),
    'ShipCapacitorSmall': (1, 2, frozenset(('solid', 'power'))),
    'ShipCapacitor': (3, 5, frozenset(('solid', 'power'))),
})
BUILDINGS.update({k: (*size, frozenset(('part', 'closed'))) for k, size in CORNERS.items()})


def occupied(x, z, rot, w, h):
    """GenAdj.OccupiedRect"""
    if w != 1 or h != 1:
        if rot in (1, 3):
            w, h = h, w
        if rot == 1 and h % 2 == 0:
            z -= 1
        elif rot == 2:
            if w % 2 == 0:
                x -= 1
            if h % 2 == 0:
                z -= 1
        elif rot == 3 and w % 2 == 0:
            x -= 1
    x0, z0 = x - (w - 1) // 2, z - (h - 1) // 2
    return [(x0 + i, z0 + j) for j in range(h) for i in range(w)]


class Design:
    """symbols of a design (key -> inner xml of its value) and its parts (x, z, rot, key)"""

    def __init__(self, symbol_table, big_string, core=None):
        self.core = core  # the main bridge (x, z, rot, name), it is not one of the parts
        self.symbols = {}
        for key, value in re.findall(r'<li>\s*<key>(.*?)</key>\s*<value>(.*?)</value>\s*</li>', symbol_table, re.S):
            self.symbols[unescape(key)] = value
        self.names = {k: field(v, 'shapeOrDef') for k, v in self.symbols.items()}
        self.parts = []
        for part in big_string.split('|'):
            x, z, rot, key = part.split(',')
            self.parts.append((int(x), int(z), int(rot), unescape(key)))
        self.made = {}
        self.log = []
        self.free = (c for c in map(chr, range(ord('!'), 0x24F)) if c.isprintable() and c not in ',|<>&"\' \u00a0\u00ad' and c not in self.symbols)

    def symbol(self, name, stuff=None, color=None):
        """key of a part, a new one if the design does not have it"""
        key = self.made.get((name, stuff, color))
        if key is None:
            key = self.made[(name, stuff, color)] = next(self.free)
            self.symbols[key] = '\n' + ''.join('\t\t\t\t\t<%s>%s</%s>\n' % (tag, value, tag) for tag, value in (('shapeOrDef', name), ('stuff', stuff), ('colorDef', color)) if value) + '\t\t\t\t'
            self.names[key] = name
        return key

    def table(self):
        used = {p[3] for p in self.parts}
        return ''.join('\n\t\t\t<li>\n\t\t\t\t<key>%s</key>\n\t\t\t\t<value>%s</value>\n\t\t\t</li>' % (escape(k), v) for k, v in self.symbols.items() if k in used) + '\n\t\t'

    def big_string(self):
        return '|'.join('%d,%d,%d,%s' % (x, z, rot, escape(key)) for x, z, rot, key in self.parts)


def field(value, tag):
    m = re.search(r'<%s>\s*(.*?)\s*</%s>' % (tag, tag), value, re.S)
    return m.group(1) if m else None


def neighbours(c):
    return [(c[0] + d[0], c[1] + d[1]) for d in FACING]


def groups_of(cells):
    left, groups = set(cells), []
    while left:
        stack = [left.pop()]
        group = set(stack)
        while stack:
            for n in neighbours(stack.pop()):
                if n in left:
                    left.remove(n)
                    group.add(n)
                    stack.append(n)
        groups.append(group)
    return groups


def modernize(design):
    """puts the parts of gravships in place of the old ones"""
    if not OLD.intersection(design.names[p[3]] for p in design.parts):
        return False
    plated, floor, built, closed, lines, pipes = set(), set(), set(), set(), set(), set()
    for x, z, rot, key in design.parts:
        name = design.names[key]
        if name == FLOOR:
            plated.add((x, z))
            floor.add((x, z))
        if name not in BUILDINGS:
            continue
        w, h, flags = BUILDINGS[name]
        for c in occupied(x, z, rot, w, h):
            if 'part' in flags and name not in CORNERS:
                floor.add(c)
            (plated if 'plating' in flags else built).add(c)
            if 'closed' in flags:
                closed.add(c)
            if 'conduit' in flags:
                lines.add(c)
            if 'pipe' in flags:
                pipes.add(c)

    result, walls, left_out = [], set(), []

    def add(c, name, stuff=None, color=None, rot=0):
        result.append((c[0], c[1], rot, design.symbol(name, stuff, color)))

    def add_floor(c):
        if c not in plated:
            plated.add(c)
            add(c, FLOOR)

    def add_line(c):
        if c not in lines:
            lines.add(c)
            add(c, CONDUIT)

    def add_wall(c, color, conduits):
        add_floor(c)
        if c not in walls:
            walls.add(c)
            add(c, HULL, HULL_STUFF, color)
        if conduits:
            add_line(c)
            if c not in pipes:
                pipes.add(c)
                add(c, HEAT_CONDUIT)

    for part in design.parts:
        x, z, rot, key = part
        c, name, color = (x, z), design.names[key], field(design.symbols[key], 'colorDef')
        if name == 'ShipHullTile':
            add(c, FLOOR)
        elif name in ('Ship_Beam', 'Ship_Beam_Unpowered'):
            add_wall(c, color, name == 'Ship_Beam')
        elif name == 'ShipAirlock':
            add_floor(c)
            add(c, DOOR, HULL_STUFF, color)
            add_line(c)
        elif name == 'ShipAirlockBeam':
            outside = (x - FACING[rot][0], z - FACING[rot][1])
            add_wall(c, color, True)
            if outside not in built:  # else there is no place for the clamp, the wall stays
                add(outside, CLAMP, rot=rot)
        elif name in CORNERS:
            for v in occupied(x, z, rot, *CORNERS[name]):  # some of them close a room
                if any(n in floor and n not in closed for n in neighbours(v)):
                    add_wall(v, color, False)
            left_out.append((occupied(x, z, rot, *CORNERS[name]), color))
        else:
            result.append(part)

    # others are all that holds two parts of a ship together
    groups = groups_of(floor | walls)
    for cells, color in left_out:
        near = set(cells).union(*(neighbours(v) for v in cells))
        joined = [g for g in groups if not near.isdisjoint(g)]
        if len(joined) < 2:
            continue
        for v in cells:
            add_wall(v, color, False)
        joined[0].update(cells, *joined[1:])
        groups = [g for g in groups if not any(g is j for j in joined[1:])]
    design.parts = result
    return True


def turn_seats(design):
    """the core is changed in convert_text"""
    if SEAT not in {design.names[p[3]] for p in design.parts}:
        return False
    design.parts = [(x, z, (rot + 2) % 4, design.symbol(CONSOLE)) if design.names[key] == SEAT else (x, z, rot, key) for x, z, rot, key in design.parts]
    return True


def linked(cells):
    """in one piece"""
    return len(groups_of(cells)) < 2


def swap_capacitors(design):
    old = [(p, occupied(*p[:3], *BUILDINGS[design.names[p[3]]][:2])) for p in design.parts if design.names[p[3]] in CAPACITORS]
    if not old:
        return False
    floor, solid, closed, walls, power = set(), set(), set(), set(), set()
    all_parts = [(x, z, rot, design.names[key]) for x, z, rot, key in design.parts] + ([design.core] if design.core else [])
    for x, z, rot, name in all_parts:
        if name == FLOOR:
            floor.add((x, z))
        if name not in BUILDINGS or name in CAPACITORS:
            continue
        w, h, flags = BUILDINGS[name]
        cells = occupied(x, z, rot, w, h)
        if 'part' in flags:
            floor.update(cells)
        if 'solid' in flags or name in KEEP_FREE:
            solid.update(cells)
        if 'closed' in flags:
            closed.update(cells)
            if 'user' not in flags:  # not a door
                walls.update(cells)
        if 'power' in flags:
            power.update(cells)
    chance = random.Random(len(design.parts))  # the same result every time
    placed = []
    nets = groups_of(power.union(*(cells for _, cells in old)))
    nets.sort(key=min)
    for net in nets:
        mine = [(p, cells) for p, cells in old if cells[0] in net]
        if not mine:
            continue
        freed = set().union(*(cells for _, cells in mine))
        lines = net - freed | (net & power)
        others = set().union(*(n for n in nets if n is not net))
        energy = sum(CAPACITORS[design.names[p[3]]] for p, _ in mine)
        wanted = -(-energy * 9 // 10 // CAPACITOR_ENERGY)  # at least 90 %
        for doors in (False, True):  # stay in the room if there is enough space
            distance, border = {c: 0 for c in freed}, sorted(freed)
            for far in range(1, 9):
                border = [n for n in dict.fromkeys(n for c in border for n in neighbours(c)) if n not in distance and n in floor and (n not in (walls if doors else closed))]
                distance.update((n, far) for n in border)
            spots = []
            for c in sorted(distance):
                for rot in (0, 1):
                    cells = occupied(*c, rot, 1, 3)
                    if any(v not in distance or v in solid or v not in floor for v in cells):
                        continue
                    around = {n for v in cells for n in neighbours(v)}
                    if not others.isdisjoint(around.union(cells)) or net.isdisjoint(around.union(cells)):
                        continue
                    spots.append((sum(1 + distance[v] / 4 for v in cells if v not in freed), sum(n in solid or n not in floor for n in around), c, rot, frozenset(cells)))
            best = None
            for attempt in range(150):
                taken, chosen, cost = set(), [], 0
                noise = 0 if attempt == 0 else 1.5
                for spot in sorted(spots, key=lambda s: (s[0] - s[1] * 0.05 + chance.random() * noise, s[2], s[3])):
                    if len(chosen) == wanted:
                        break
                    if taken.isdisjoint(spot[4]):
                        taken |= spot[4]
                        chosen.append(spot)
                        cost += spot[0]
                if best is None or (-len(chosen), cost) < best[:2]:
                    best = (-len(chosen), cost, chosen)
                if len(chosen) == wanted and cost <= max(0, wanted * 3 - len(freed)):
                    break
            if -best[0] == wanted:
                break
        chosen = best[2]
        design.log.append([energy, len(chosen) * CAPACITOR_ENERGY, wanted, len(mine), max((max(distance[v] for v in s[4]) for s in chosen), default=0), 0])
        if not chosen:  # tiny ships, and capacitors that do not stand on a ship: batteries have the size of the small one
            for (x, z, rot, key), cells in mine:
                if design.names[key] != 'ShipCapacitorSmall':
                    sys.exit('no place for a capacitor at %d, %d' % (x, z))
                placed.append(((x, z), rot, 'Battery'))
            continue
        covered = set().union(*(s[4] for s in chosen))
        solid |= covered
        placed += [(s[2], s[3], CAPACITOR) for s in chosen]
        # the old ones carried power too: conduits where they are needed for that
        filled = sorted(freed - covered - lines)
        whole = lines | covered | set(filled)
        for c in filled:
            if linked(whole - {c}):
                whole.remove(c)
        placed_lines = [c for c in filled if c in whole]
        design.log[-1][5] = len(placed_lines)
        placed += [(c, 0, CONDUIT) for c in placed_lines]
    design.parts = [p for p in design.parts if design.names[p[3]] not in CAPACITORS]
    design.parts += [(*c, rot, design.symbol(name)) for c, rot, name in placed]
    return True


PASSES = [modernize, turn_seats, swap_capacitors]
BLOCK = re.compile(r'(<symbolTable>)(.*?)\s*(</symbolTable>.*?<bigString>)(.*?)(</bigString>)', re.S)
SHIP = re.compile(r'<SaveOurShip2\.ShipDef\b.*?</SaveOurShip2\.ShipDef>', re.S)
CORE = re.compile(r'<core>.*?</core>', re.S)


def core_of(text):
    m = CORE.search(text)
    if not m or not field(m.group(0), 'shapeOrDef'):
        return None
    return (int(field(m.group(0), 'x')), int(field(m.group(0), 'z')), int(field(m.group(0), 'rot') or 0), field(m.group(0), 'shapeOrDef'))


def turn_core(m):
    core = m.group(0)
    if field(core, 'shapeOrDef') != SEAT:
        return core
    rot = (int(field(core, 'rot') or 0) + 2) % 4
    core = core.replace(SEAT, CONSOLE)
    if field(core, 'rot') is None:
        return re.sub(r'(\s*)(<z>.*?</z>)', lambda z: z.group(0) + z.group(1) + '<rot>%d</rot>' % rot, core)
    return re.sub(r'<rot>.*?</rot>', '<rot>%d</rot>' % rot, core)


def convert_text(text, log=None):
    def ship(m):
        core = core_of(m.group(0))

        def replace(block):
            design = Design(block.group(2), block.group(4), core)
            if not any([p(design) for p in PASSES]):
                return block.group(0)
            if log is not None:
                log.append((field(m.group(0), 'defName'), design))
            return block.group(1) + design.table() + block.group(3) + design.big_string() + block.group(5)
        return CORE.sub(turn_core, BLOCK.sub(replace, m.group(0)))
    return SHIP.sub(ship, text)


def main():
    changed = 0
    for path in sorted(f for pattern in FILES for f in glob.glob(pattern, recursive=True)):
        with open(path, encoding='utf-8', newline='') as f:
            raw = f.read()
        text = raw.replace('\r\n', '\n')
        new = convert_text(text)
        if new == text:
            continue
        changed += 1
        if '--check' in sys.argv:
            print('old parts in', os.path.relpath(path, MOD))
            continue
        with open(path, 'w', encoding='utf-8', newline='') as f:
            f.write(new.replace('\n', '\r\n') if '\r\n' in raw else new)
    print('designs changed:' if '--check' not in sys.argv else 'designs with old parts:', changed)
    return 1 if changed and '--check' in sys.argv else 0


if __name__ == '__main__':
    sys.exit(main())
