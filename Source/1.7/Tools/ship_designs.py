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
  Ship_Engine_Small, Ship_Engine -> one or two small thrusters at the stern of the old place, gravship hull in the rest of it,
                                   and astrofuel tanks with pipes. The stern gets one cell longer if there is no room for a tank
  ShipInside_PassiveVent        -> gravship hull with an oxygen pump on the inner side, oxygen tanks and pipes. The tank gets a bulge in the hull if there
                                   is no room for it inside, but the smallest ships have no pumps then (rooms start with air). Start ships and stations get heaters
  ShipInside_SolarGenerator     -> gravship hull with solar panelling on the three cells outside where it was folded out

Run it again after new designs came from upstream (take their version of a file in a merge conflict).
Designs that are converted already do not change.

usage: python ship_designs.py [--check]        --check only reports what would change
"""
import glob
import heapq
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

ROCKETS = {'Ship_Engine_Small': (2, (0,)), 'Ship_Engine': (3, (0, 2))}  # width, and the columns where the thrusters go
JT_DRIVE = 'Ship_Engine_Interplanetary'  # the game puts two small thrusters in its place as long as the player does not have the drive (ShipDesignParts.cs)
THRUSTER, THRUSTER_ZONE = 'SmallThruster', 5
TANK, LARGE_TANK, PIPE = 'ChemfuelTank', 'LargeChemfuelTank', 'VGE_HiddenAstrofuelPipe'
THRUST_PER_TANK = 8  # the rocket engines had 100 fuel for each
VENT, PUMP, OXYGEN_TANK, OXYGEN_PIPE, HEATER = 'ShipInside_PassiveVent', 'OxygenPump', 'VGE_SmallOxygenTank', 'VGE_HiddenOxygenPipe', 'Heater'
PUMPS_PER_TANK = 10
SMALL_SHIP = 9  # so many pumps are not worth a bulge in the hull for a tank
SOLAR_WALL, PANEL, PANELS = 'ShipInside_SolarGenerator', 'VGE_SolarPanelling', 3
HEATED = re.compile('StartShip|StartSite|Station|0$|AfterlifeVault')  # people live there for a long time
CELLS_PER_HEATER = 80
# where the user of a building stands
USED_FROM = {
    'AncientCryptosleepCasket': (1, 0), 'ArchoRecycler': (0, -1), 'BiofuelRefinery': (0, -1), 'Campfire': (0, -1), 'CommsConsole': (0, 2), 'CrittersleepCasket': (0, 1),
    'CrittersleepCasketLarge': (0, 2), 'Cryptonest': (0, 1), 'CryptosleepCasket': (1, 0), 'CasketFilled': (1, 0), 'DeepDrill': (0, -1), 'DrugLab': (0, -1), 'ElectricCrematorium': (0, -1),
    'ElectricSmelter': (0, -1), 'ElectricSmithy': (0, -1), 'ElectricStove': (0, -1), 'ElectricTailoringBench': (0, -1), 'FabricationBench': (0, -1), 'GroundPenetratingScanner': (0, 2),
    'HandTailoringBench': (0, -1), 'HiTechResearchBench': (0, -1), 'LongRangeMineralScanner': (0, 2), 'NutrientPasteDispenser': (0, 3), 'Piano': (0, 2), 'Ship_CryptosleepCasket': (1, 0),
    'Ship_SecurityConsole': (-1, 0), 'ShipConsoleScience': (0, 1), 'ShipConsoleTactical': (0, 1), 'SimpleResearchBench': (0, -1), 'TableButcher': (0, -1), 'TableMachining': (0, -1),
    'TableSculpting': (0, -1), 'TelescopeSpace': (0, 1), 'Turret_Mortar': (0, -1), 'VGE_CopilotConsole': (0, -1),
}
GROUND = re.compile('Tile|Carpet|_Rough|Gravel|Flagstone|PlankFloor|SoilShip|Ice$|FakeFloor|Terrain$')  # floors, all other things that are not in BUILDINGS lie or stand there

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
    VENT: (1, 1, frozenset(('part', 'closed', 'solid', 'power'))),
    SOLAR_WALL: (1, 1, frozenset(('part', 'closed', 'solid', 'power'))),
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

    def __init__(self, symbol_table, big_string, core=None, name=''):
        self.core = core  # the main bridge (x, z, rot, name), it is not one of the parts
        self.blueprint = name.startswith('BP')
        self.heated = bool(HEATED.match(name))
        self.whole = not name.startswith('StartSite')  # those are ruins
        self.longer = (0, 0)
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


def turned(v, rot):
    x, z = v
    return ((x, z), (z, -x), (-x, -z), (-z, x))[rot]


def place_of(cells, rot, w, h):
    """the position of a building that covers these cells"""
    return next(c for c in sorted(cells) if set(occupied(*c, rot, w, h)) == set(cells))


class Rocket:
    """an engine place: at(row, column) is a cell of it, row 0 is the stern"""

    def __init__(self, x, z, rot, name):
        self.rot, self.name = rot, name
        self.width, self.columns = ROCKETS.get(name, ROCKETS['Ship_Engine'])
        self.cells = set(occupied(x, z, rot, self.width, 3))
        self.ahead, self.side = FACING[rot], FACING[(rot + 1) % 4]
        self.first = min(self.row(c) for c in self.cells), min(self.column(c) for c in self.cells)

    def row(self, c):
        return c[0] * self.ahead[0] + c[1] * self.ahead[1]

    def column(self, c):
        return c[0] * self.side[0] + c[1] * self.side[1]

    def at(self, row, column):
        row, column = row + self.first[0], column + self.first[1]
        return row * self.ahead[0] + column * self.side[0], row * self.ahead[1] + column * self.side[1]

    def thrusters(self, back=0):
        return [{self.at(row - back, column) for row in (0, 1)} for column in self.columns]


def way(start, goal, allowed):
    """the cells of the shortest way, without the start"""
    distance, came, queue = {c: 0 for c in start}, {}, [(0, c) for c in sorted(start)]
    while queue:
        far, c = heapq.heappop(queue)
        if c in goal:
            cells = []
            while c in came:
                cells.append(c)
                c = came[c]
            return cells
        for n in neighbours(c):
            if n in allowed and n not in distance:
                distance[n] = far + 1
                came[n] = c
                heapq.heappush(queue, (far + 1, n))
    return None


def swap_rockets(design):
    all_parts = [(x, z, rot, design.names[key]) for x, z, rot, key in design.parts] + ([design.core] if design.core else [])
    names = {p[3] for p in all_parts}
    # a ship with nothing but JT drives needs fuel too if it has to fly without them. A blueprint always has them
    if names.isdisjoint(ROCKETS) and (JT_DRIVE not in names or not names.isdisjoint((TANK, LARGE_TANK)) or design.blueprint):
        return False
    floor, solid, doors, walls, taken, loose, used, rockets, drives, tanks, piped = set(), set(), set(), set(), set(), set(), set(), [], [], [], set()
    for x, z, rot, name in all_parts:
        if name == FLOOR:
            floor.add((x, z))
        if name in USED_FROM:
            used.add(tuple(map(sum, zip((x, z), turned(USED_FROM[name], rot)))))
        if name in ROCKETS or name == JT_DRIVE and not design.blueprint:
            (rockets if name in ROCKETS else drives).append(Rocket(x, z, rot, name))
        if name in ROCKETS:
            continue
        if name not in BUILDINGS:
            if name != FLOOR and not GROUND.search(name):
                (taken if name.startswith('SoS2_Shuttle') else loose).add((x, z))
                if name.startswith('ShipPartTurret'):  # chosen by the game, 1 to 5 cells wide
                    taken.update(occupied(x, z, 0, 5, 5))
            continue
        w, h, flags = BUILDINGS[name]
        cells = occupied(x, z, rot, w, h)
        if name in (TANK, LARGE_TANK):
            tanks.append(set(cells))
        if name == PIPE:
            piped.update(cells)
        if 'part' in flags:
            floor.update(cells)
        if 'solid' in flags or name in KEEP_FREE:
            solid.update(cells)
        if 'closed' in flags:
            (doors if 'user' in flags else walls).update(cells)
    for x, z, _, key in design.parts:  # cargo lies in an area
        size = [int(field(design.symbols[key], tag) or 0) for tag in ('width', 'height')]
        taken.update((x + i, z + j) for i in range(size[0]) for j in range(size[1]))
    engines = rockets + drives
    places = set().union(*(r.cells for r in engines))
    ship = floor | places
    old_ship = set(ship)
    closed = walls | doors | places

    # cells that the vacuum does not reach
    xs, zs = [c[0] for c in ship | closed], [c[1] for c in ship | closed]
    space, stack = {(min(xs) - 1, min(zs) - 1)}, [(min(xs) - 1, min(zs) - 1)]
    while stack:
        for n in neighbours(stack.pop()):
            if n not in space and n not in closed and min(xs) - 1 <= n[0] <= max(xs) + 1 and min(zs) - 1 <= n[1] <= max(zs) + 1:
                space.add(n)
                stack.append(n)
    free = floor - solid - walls - places
    middle = [(min(axis) + max(axis)) / 2 for axis in zip(*ship)]

    hull = [p for p in design.parts if design.names[p[3]] == HULL]
    paint = [field(design.symbols[p[3]], 'colorDef') for p in hull]
    paint = max(sorted(set(paint), key=str), key=paint.count) if paint else None
    parts = [p for p in design.parts if design.names[p[3]] not in ROCKETS]
    lines = {(p[0], p[1]) for p in parts if design.names[p[3]] == CONDUIT}

    def add(c, name, rot=0, stuff=None, color=None):
        parts.append((c[0], c[1], rot, design.symbol(name, stuff, color)))

    def add_floor(c):
        if c not in floor:
            floor.add(c)
            add(c, FLOOR)

    def add_line(c):
        if c not in lines:
            lines.add(c)
            add(c, CONDUIT)

    def add_hull(c):
        add_floor(c)
        walls.add(c)
        add(c, HULL, 0, HULL_STUFF, paint)
        add_line(c)

    def stays_open(cells, free):
        """everybody can still walk around it"""
        ring = {n for v in cells for n in neighbours(v) if n in free or n in doors} - cells
        return len(ring) < 2 or any(ring <= g for g in groups_of((free | doors) - cells))

    def place_for(size, area, free):
        """the best place for a tank: close to the engines and along the walls"""
        spots = []
        for x, z in sorted(area):
            cells = {(x + i, z + j) for i in range(size) for j in range(size)}
            if cells <= area and not any(n in doors for v in cells for n in neighbours(v)):
                stern = min(abs(x - a) + abs(z - b) for r in mine for t in r.thrusters() for a, b in t)
                spots.append((stern - 1.2 * sum(n not in free for v in cells for n in neighbours(v)), x, z, cells))
        return next((s[3] for s in sorted(spots, key=lambda s: s[:3]) if stays_open(s[3], free)), None)

    done = []
    for piece in sorted(groups_of(ship), key=min):
        mine = [r for r in engines if r.cells & piece]
        if not mine:
            continue
        thrust = sum(len(r.columns) for r in mine)
        wanted = -(-thrust // THRUST_PER_TANK)
        fuel = [t for t in tanks if t & piece]
        new = []
        inside = (free & piece) - space
        left, room = set(inside), inside - used - taken
        while len(fuel) + len(new) < wanted:
            spot = place_for(2, room - loose, left) or place_for(2, room, left)
            if not spot:
                break
            new.append(spot)
            left -= new[-1]
            room -= new[-1]
        if len(fuel) + len(new) < wanted:
            spot = place_for(3, inside - used - taken - loose, inside)
            if spot:
                new = [spot]
        back = 0
        if not fuel and not new and not drives:
            astern = [r.at(-far, column) for r in mine for far in range(1, THRUSTER_ZONE + 2) for column in range(r.width)]
            if not any(c in floor or c in solid or c in places for c in astern) and design.whole:
                back = 1
                # as many tanks as needed, in the engines in the middle and never in only one of a pair
                off = {r: abs(sum(r.column(c) for c in r.cells) / len(r.cells) - r.side[0] * middle[0] - r.side[1] * middle[1]) for r in mine}
                holders = sorted(mine, key=lambda r: (off[r], r.first))
                while wanted < len(holders) and off[holders[wanted]] - off[holders[wanted - 1]] < 1:
                    wanted += 1
                holders = holders[:wanted]
            else:  # in a ruin it can stand outside
                spot = place_for(2, (free & piece) - used - taken - loose, free & piece)
                new = [spot] if spot else []
        for r in mine:
            if r.name == JT_DRIVE:
                continue
            if len(r.columns) == 1:  # the hull goes on the inner side
                axis = 0 if r.side[0] else 1
                r.columns = max(((0,), (1,)), key=lambda c: abs(r.at(0, c[0])[axis] - middle[axis]))
            area = r.cells | {r.at(-back, column) for column in range(r.width)}
            stands = set().union(*r.thrusters(back))
            for t in r.thrusters(back):
                add(place_of(t, r.rot, 1, 2), THRUSTER, r.rot)
            if back and r in holders:
                side = r.columns[0] and r.width - 2
                tank = {r.at(row, column + side) for row in (1, 2) for column in (0, 1)}
                new.append(tank)
                stands |= tank
            for c in sorted(area):
                if c in stands:
                    add_floor(c)
                    if c in r.cells:
                        add_line(c)
                elif c in r.cells or any(n in stands for n in neighbours(c)):
                    add_hull(c)
            if back and r in holders:  # tanks are not airtight
                for c in sorted({n for v in tank for n in neighbours(v)} - floor - ship - area):
                    add_hull(c)
            solid |= stands
        # things that lie or stand where a tank goes move to the next free cell
        full = set().union(*new)
        for i, (x, z, rot, key) in enumerate(parts):
            if (x, z) in full & loose and design.names[key] not in BUILDINGS and design.names[key] != FLOOR and not GROUND.search(design.names[key]):
                spots = inside - full - taken - loose or inside - full - taken
                c = min(spots, key=lambda c: (abs(c[0] - x) + abs(c[1] - z), c))
                loose.add(c)
                parts[i] = (*c, rot, key)
        for t in new:
            size = 3 if len(t) == 9 else 2
            add(place_of(t, 0, size, size), LARGE_TANK if size == 3 else TANK)
            for c in t:
                add_floor(c)
        # one net for all of them
        targets = [t for r in mine for t in r.thrusters(back)]
        fuel += new
        pipes = []
        if fuel:
            net = set(fuel[0]) | (piped & piece)
            for target in fuel[1:] + targets:
                cells = way(net, target, floor | piece)
                if cells is None:
                    sys.exit('no way for a pipe')
                pipes += [c for c in cells if c not in target and c not in piped]
                net |= target | set(cells)
        for c in dict.fromkeys(pipes):
            add(c, PIPE)
        for r in mine:
            for t in r.thrusters(back):
                zone = {(c[0] - r.ahead[0] * far, c[1] - r.ahead[1] * far) for c in t for far in range(1, THRUSTER_ZONE + 1)} - t
                blocked = zone & (floor | solid | walls)
                if blocked:
                    done.append('exhaust blocked at %s' % (min(blocked),))
        done.append((thrust, len(new), len(fuel), back, len(set(pipes))))
    design.log += done
    cells = floor | ship
    design.longer = tuple((max(c[i] for c in cells) - min(c[i] for c in cells)) - (max(c[i] for c in old_ship) - min(c[i] for c in old_ship)) for i in (0, 1))
    design.parts = parts
    return True


def connected(cells, area, without):
    """there is a way between all of them. Stops as soon as it is clear"""
    left, queue = set(cells), [min(cells)]
    seen = set(queue)
    for c in queue:
        left.discard(c)
        if not left:
            return True
        for n in neighbours(c):
            if n in area and n not in without and n not in seen:
                seen.add(n)
                queue.append(n)
    return False


class Layout:
    """what is where in a design"""

    def __init__(self, design):
        self.floor, self.solid, self.doors, self.walls, self.taken, self.loose, self.used = set(), set(), set(), set(), set(), set(), set()
        self.cells = {}  # of every building
        for x, z, rot, name in [(x, z, rot, design.names[key]) for x, z, rot, key in design.parts] + ([design.core] if design.core else []):
            if name == FLOOR:
                self.floor.add((x, z))
            if name in USED_FROM:
                self.used.add(tuple(map(sum, zip((x, z), turned(USED_FROM[name], rot)))))
            if name not in BUILDINGS:
                if name != FLOOR and not GROUND.search(name):
                    (self.taken if name.startswith('SoS2_Shuttle') else self.loose).add((x, z))
                    if name.startswith('ShipPartTurret'):  # chosen by the game, 1 to 5 cells wide
                        self.taken.update(occupied(x, z, 0, 5, 5))
                continue
            w, h, flags = BUILDINGS[name]
            cells = occupied(x, z, rot, w, h)
            self.cells.setdefault(name, []).append((x, z, rot, cells))
            if 'part' in flags:
                self.floor.update(cells)
            if 'solid' in flags or name in KEEP_FREE:
                self.solid.update(cells)
            if 'closed' in flags:
                (self.doors if 'user' in flags else self.walls).update(cells)
        for x, z, _, key in design.parts:  # cargo lies in an area
            size = [int(field(design.symbols[key], tag) or 0) for tag in ('width', 'height')]
            self.taken.update((x + i, z + j) for i in range(size[0]) for j in range(size[1]))
        closed = self.walls | self.doors
        everything = self.floor | closed
        xs, zs = [c[0] for c in everything], [c[1] for c in everything]
        # cells that the vacuum reaches
        x0, x1, z0, z1 = min(xs) - 1, max(xs) + 1, min(zs) - 1, max(zs) + 1
        self.space, stack = {(x0, z0)}, [(x0, z0)]
        while stack:
            for n in neighbours(stack.pop()):
                if n not in self.space and n not in closed and x0 <= n[0] <= x1 and z0 <= n[1] <= z1:
                    self.space.add(n)
                    stack.append(n)
        self.rooms = groups_of(self.floor - closed - self.space)

    def outside(self, c):
        return c in self.space or c not in self.floor and c not in self.walls and c not in self.doors

    def spot(self, size, area, blocked, near=()):
        """the best free place in an area: along the walls, close to some cells, and everybody can still walk around it"""
        free = area - self.solid
        room = free - self.used - self.taken - blocked
        for left in (room - self.loose, room):
            spots = []
            for x, z in sorted(left):
                cells = {(x + i, z + j) for i in range(size) for j in range(size)}
                if cells <= left and not any(n in self.doors for v in cells for n in neighbours(v)):
                    far = min((abs(x - a) + abs(z - b) for a, b in near), default=0)
                    spots.append((far * 0.2 - 1.2 * sum(n not in free for v in cells for n in neighbours(v)), x, z, cells))
            for _, _, _, cells in sorted(spots, key=lambda s: s[:3]):
                ring = {n for v in cells for n in neighbours(v) if n in free or n in self.doors} - cells
                if len(ring) < 2 or connected(ring, free | self.doors, cells):
                    return cells
            if size == 1:
                break  # a heater does not move things
        return None


    def bulge(self, piece, exhaust):
        """a place for a tank outside, in the deepest notch of the hull and near the middle"""
        ship = self.floor | self.walls | self.doors
        limits = [(min(axis), max(axis)) for axis in zip(*ship)]
        middle = [sum(axis) / 2 for axis in limits]
        ports = {(c[0] + i, c[1] + j) for c in self.doors if any(n in self.space for n in neighbours(c)) for i in range(-4, 5) for j in range(-4, 5)}
        blocked = self.solid | self.taken | self.used | self.loose | exhaust | ports
        spots = []
        for x, z in {(c[0] + i, c[1] + j) for c in self.walls & piece for i in range(-2, 2) for j in range(-2, 2)}:
            cells = {(x + i, z + j) for i in range(2) for j in range(2)}
            ring = {n for v in cells for n in neighbours(v)} - cells
            touching = ring & self.walls
            if len(touching) < 2 or any(v in blocked or v in ship for v in cells) or any(v in blocked or v in ship for v in ring - touching):
                continue
            longer = sum(not limits[i][0] <= v[i] <= limits[i][1] for v in ring for i in (0, 1))
            spots.append((longer - 2 * len(touching) + 0.1 * min(abs(x + 0.5 - middle[0]), abs(z + 0.5 - middle[1])), x, z, cells))
        return min(spots, key=lambda s: s[:3])[3] if spots else None


def swap_vents(design):
    """the vents and the solar generators in the walls"""
    if not {VENT, SOLAR_WALL}.intersection(design.names[p[3]] for p in design.parts):
        return False
    lay = Layout(design)
    before = lay.floor | lay.walls | lay.doors
    power = {c for name, places in lay.cells.items() if 'power' in BUILDINGS[name][2] for t in places for c in t[3]}
    paint = {(p[0], p[1]): field(design.symbols[p[3]], 'colorDef') for p in design.parts if design.names[p[3]] == HULL}
    colors = list(paint.values())
    common = max(sorted(set(colors), key=str), key=colors.count) if colors else None
    plated, lines, pipes = ({(p[0], p[1]) for p in design.parts if design.names[p[3]] == name} for name in (FLOOR, CONDUIT, HEAT_CONDUIT))
    exhaust = set()
    for name in (THRUSTER, JT_DRIVE, 'Ship_Engine_Large', 'Ship_Engine_Interplanetary_Large'):
        for x, z, rot, cells in lay.cells.get(name, ()):
            exhaust.update((c[0] - FACING[rot][0] * far, c[1] - FACING[rot][1] * far) for c in cells for far in range(1, THRUSTER_ZONE + 3))
    result = []

    def add(c, name, rot=0, stuff=None, color=None):
        result.append((c[0], c[1], rot, design.symbol(name, stuff, color)))

    def add_floor(c):
        if c not in plated:
            plated.add(c)
            lay.floor.add(c)
            add(c, FLOOR)

    pumps, panels, short = [], [], 0
    for part in design.parts:
        x, z, rot, key = part
        c, name = (x, z), design.names[key]
        if name not in (VENT, SOLAR_WALL):
            result.append(part)
            continue
        add_floor(c)
        near = [paint[n] for n in neighbours(c) if n in paint]
        add(c, HULL, 0, HULL_STUFF, field(design.symbols[key], 'colorDef') or (max(sorted(set(near), key=str), key=near.count) if near else common))
        if c not in lines:
            lines.add(c)
            add(c, CONDUIT)
        if c not in pipes:
            pipes.add(c)
            add(c, HEAT_CONDUIT)
        ahead = FACING[rot]
        if name == VENT:
            pumps.append(((x + ahead[0], z + ahead[1]), (rot + 2) % 4))  # it faces the wall that it hangs on
            continue
        for far in range(1, PANELS + 1):
            v = (x - ahead[0] * far, z - ahead[1] * far)
            if not lay.outside(v) or v in lay.solid or v in exhaust or v in lay.taken or v in lay.used:
                short += PANELS + 1 - far
                break
            lay.solid.add(v)
            panels.append(v)
    for v in panels:
        add_floor(v)
        add(v, PANEL)

    # one net of oxygen for each part of the ship that is in one piece
    dropped, tanks, bulges, heaters = 0, 0, 0, 0
    whole = lay.floor | lay.walls | lay.doors
    vented = [room for room in lay.rooms if any(c in room for c, _ in pumps)]
    for piece in sorted(groups_of(whole), key=min):
        mine = sorted({(c, rot) for c, rot in pumps if c in piece and any(c in room for room in vented)})
        if not mine:
            continue
        wanted, new = -(-len(mine) // PUMPS_PER_TANK), []
        have = [set(t[3]) for t in lay.cells.get(OXYGEN_TANK, ()) if t[3][0] in piece]
        area = set().union(*(room for room in lay.rooms if room <= piece))
        while len(have) + len(new) < wanted:
            t = lay.spot(2, area, {c for c, _ in mine}, [c for c, _ in mine])
            if not t:
                break
            new.append(t)
            lay.solid |= t
        if not have and not new and len(mine) > SMALL_SHIP:
            t = lay.bulge(piece, exhaust)
            if t:
                new.append(t)
                lay.solid |= t
                bulges += 1
                for c in sorted(t):
                    add_floor(c)
                for c in sorted({n for v in t for n in neighbours(v)} - t - lay.walls - lay.doors):  # tanks are not airtight
                    add_floor(c)
                    lay.walls.add(c)
                    lay.solid.add(c)
                    add(c, HULL, 0, HULL_STUFF, common)
                piece = piece | {n for v in t for n in neighbours(v)}
        if not have and not new:
            dropped += len(mine)
            continue
        # things that lie where a tank goes move to the next free cell
        full = set().union(*new)
        for i, (x, z, rot, key) in enumerate(result):
            if (x, z) in full & lay.loose and design.names[key] not in BUILDINGS and design.names[key] != FLOOR and not GROUND.search(design.names[key]):
                spots = area - lay.solid - lay.taken - lay.loose or area - lay.solid - lay.taken
                c = min(spots, key=lambda c: (abs(c[0] - x) + abs(c[1] - z), c))
                lay.loose.add(c)
                result[i] = (*c, rot, key)
        for t in new:
            add(place_of(t, 0, 2, 2), OXYGEN_TANK)
        tanks += len(new)
        for c, rot in mine:
            add(c, PUMP, rot)
        stores = have + new
        net = set(stores[0]) | {t[3][0] for t in lay.cells.get(OXYGEN_PIPE, ()) if t[3][0] in piece}
        piped = set(net)
        far = {c: min(abs(c[0] - a) + abs(c[1] - b) for a, b in stores[0]) for c, _ in mine}
        for goal in stores[1:] + [{c} for c in sorted(far, key=lambda c: (far[c], c))]:
            if goal <= net:
                continue
            cells = way(goal, net, piece)
            if cells is None:
                sys.exit('no way for an oxygen pipe')
            for c in cells:
                if c not in piped:
                    piped.add(c)
                    add(c, OXYGEN_PIPE)
            net |= goal | set(cells)
            if len(goal) == 1 and not goal <= piped:
                piped |= goal
                add(min(goal), OXYGEN_PIPE)
    if design.heated:
        pumped = {c for c, _ in pumps}
        for room in vented:
            have = sum(c[3][0] in room for c in lay.cells.get(HEATER, ()))
            supplied = {c for c in room if any((c[0] + i, c[1] + j) in power for i in range(-5, 6) for j in range(-5, 6))}
            for _ in range(have, -(-len(room) // CELLS_PER_HEATER)):
                t = lay.spot(1, room, pumped | (room - supplied))
                if not t:
                    break
                lay.solid |= t
                heaters += 1
                add(min(t), HEATER)
    design.log.append(('pumps', len(pumps), 'outside', sum(not any(c in room for room in vented) for c, _ in pumps), 'no tank', dropped, 'tanks', tanks, 'bulges', bulges, 'panels', len(panels), 'short', short, 'heaters', heaters))
    after = before | lay.floor
    grown = [max(c[i] for c in after) - min(c[i] for c in after) - max(c[i] for c in before) + min(c[i] for c in before) for i in (0, 1)]
    design.longer = tuple(map(sum, zip(design.longer, grown)))
    design.parts = result
    return True


PASSES = [modernize, turn_seats, swap_capacitors, swap_rockets, swap_vents]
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
        core, longer = core_of(m.group(0)), [0, 0]

        def replace(block):
            design = Design(block.group(2), block.group(4), core, field(m.group(0), 'defName'))
            if not any([p(design) for p in PASSES]):
                return block.group(0)
            longer[:] = design.longer
            if log is not None:
                log.append((field(m.group(0), 'defName'), design))
            return block.group(1) + design.table() + block.group(3) + design.big_string() + block.group(5)
        text = CORE.sub(turn_core, BLOCK.sub(replace, m.group(0)))
        for tag, more in zip(('sizeX', 'sizeZ'), longer):
            text = re.sub(r'<%s>\s*(\d+)\s*</%s>' % (tag, tag), lambda size: '<%s>%d</%s>' % (tag, int(size.group(1)) + more, tag), text)
        return text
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
