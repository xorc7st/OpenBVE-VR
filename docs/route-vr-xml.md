# A route's VR file (`<route>.vr.xml`), format 1

A route can have a small XML file beside it that tells OpenBVE VR about the things on the route a player can touch
or must look at: punch boxes and other buttons, conductor's (zebra) boards, the points they work, and the platform
monitors. RouteBuilder Studio writes it when it saves or exports a route; OpenBVE VR reads it when the route loads.
Other OpenBVE programs never look at it, so the route itself stays an ordinary route that works everywhere.

**Keep this file the same in both projects**: `OpenBVE-VR/docs/route-vr-xml.md` (the reader) and
`RouteBuilder Studio/docs/route-vr-xml.md` (the writer). Change the version number for a change old readers would get
wrong; readers skip elements and attributes they don't know.

## Where it is

Same folder and name as the route file, with `.vr.xml` in place of the route's extension:
`Railway\Route\My line.csv` → `Railway\Route\My line.vr.xml`. Names are matched without regard to case.

## Places

Every placed element uses the same attributes. They mean what `Track.FreeObj` means:

| Attribute | Meaning | Default |
|---|---|---|
| `position` | Metres along Rail 0 (OpenBVE's track position, after `Options.UnitOfLength`) | required |
| `rail` | The CSV rail index `x` and `y` are measured from (`-1`: Rail 0, but level, not tilted with its cant) | `0` |
| `x` | Metres right of that rail | `0` |
| `y` | Metres above that rail's top | `0` |
| `yaw` | Degrees, turning right, from facing up the line (the way distance grows) | `0` |

Numbers are written with a `.` decimal point, whatever the computer's language.

An element may also give `object`: the file name of the model the route places there with `Track.FreeObj`, as the
route's `Structure.FreeObj` line names it (relative to the Object folder). A reader may use the real placement of that
free object (the one with that file nearest the given place, within 5 m) instead of working the place out again, so
the VR parts line up exactly with the model on curves. OpenBVE VR compares names in lower case, with `/` read as `\`
and a leading `\` dropped, against the end of the full path.

An object's own frame (for the parts on it): **X right, Y up, Z forward**, as in an OpenBVE object file, before its yaw.

## Elements

```xml
<?xml version="1.0" encoding="utf-8"?>
<VrRoute version="1" generator="RouteBuilder Studio 0.13.56">

  <!-- Points the route's file has as Track.Switch / Track.SwitchT. -->
  <Points name="P1" position="1250" rail="0" branch="3" trailing="false" />

  <!-- A conductor's (zebra) indication board. -->
  <ConductorBoard position="2034.2" rail="0" x="-2.4" y="3.65" yaw="180" object="RouteBuilderStudio\My line\zebra.b3d" />

  <!-- Platform monitors at one station: auto (OpenBVE VR places them, the default) or off. -->
  <Station index="3" name="Pelham Bay Park" monitors="off" />

  <!-- Something with buttons on it: a punch box by a home signal. -->
  <Interactable id="o7f3" name="PB 1 (D1)" kind="punchbox" position="1180" rail="0" x="2.6" y="0" yaw="0"
                object="RouteBuilderStudio\My line\made_punchbox_2.b3d">
    <Button id="b1" label="1" x="-0.36" y="2.05" z="0.06" size="0.045" push="1,0,0" colour="#F4F1E8"
            latching="false" lamp="true">
      <SetPoints name="P1" reverse="true" />
      <SetPoints name="P2" reverse="true" />
      <Message text="Route set: D1 to the express" />
    </Button>
    <Button id="b2" label="2" x="-0.36" y="1.93" z="0.06" size="0.045" push="1,0,0" lamp="true">
      <SetPoints name="P1" reverse="false" />
      <Message text="Route set: D1 to the local" />
    </Button>
  </Interactable>
</VrRoute>
```

### `Points`

Points the route file has as switches:
- where a branch rail leaves rail *n* going up the line (it starts there), RouteBuilder writes
  `Track.Switch n;b;n;;Name`;
- where it joins rail *n* (it ends there), it writes `Track.SwitchT n;b;n;;Name`.

**Normal** means set to rail *n*; **reverse** means set to the branch, rail *b*. `name` is the name the switch has in
the route file, which is how a reader finds it in `CurrentRoute.Switches`. `position`, `rail` and `branch` say which one
it is when two have the same name. `trailing="true"` marks a `SwitchT`. OpenBVE puts a switch at the start of the block
holding its `Track.Switch` line; a train is "over the points" when any car is within its half-length plus 0.5 m of
that place.

OpenBVE can't load a route that has both switches and `Track.Turn`, so RouteBuilder writes no switches into one with
`Track.Turn`.

### `ConductorBoard`

A conductor's indication board: its middle, and `yaw` the way its face looks (180 faces a train coming up the line).
The middle is always taken from `position`, `x` and `y` (a model's origin is seldom its middle); `object` only helps a
reader turn it the way the model is turned. A reader adds these to the boards it finds by file name (`conductorsboard`, `zebra`), and drops any found by name within
2 m of one listed here, so a board is never counted twice.

### `Station`

- `index` is the station's number in the route (0 is the first `Track.Sta`).
- `name` is there to check against.
- `monitors="off"` turns off the platform CCTV monitors OpenBVE VR would put at that station; `auto` keeps them.

### `Interactable`

Something on the route with parts a hand presses.

| Attribute | Meaning |
|---|---|
| `id` | Unique within the file |
| `name` | What it is called, for messages and the log |
| `kind` | `punchbox`, `button` or `panel`, used only for messages and the log |
| place | The place attributes above |
| `object` | The model drawn there, as above |

The route's own model is drawn by OpenBVE as usual and has **no button caps**, only the holes or rings where they sit.
OpenBVE VR draws the caps and makes them move.

### `Button`

A button on an interactable.

| Attribute | Meaning | Default |
|---|---|---|
| `id` | Unique within its interactable | required |
| `label` | Drawn on the cap's face (long labels come out small) | `""` |
| `x`, `y`, `z` | The middle of the cap's front face at rest, in the interactable's frame. OpenBVE VR's cap runs 30 mm back from it along `push` and moves 8 mm in, so put the face 10–12 mm proud of the box | `0` |
| `size` | The cap's diameter, metres | `0.04` |
| `push` | The way the cap moves when pushed in, in the interactable's frame | `0,0,1` |
| `colour` | The cap's colour, `#RRGGBB` | `#F4F1E8` |
| `latching` | `true`: it stays in until pushed again; `false`: it springs back | `false` |
| `lamp` | `true`: the cap lights while everything it sets is set that way (a button that sets nothing: while it's latched in) | `false` |

What a button does is listed inside it, in order, when it fires (once, at about 60% of its travel, like the cab's
buttons):

| Element | What it does |
|---|---|
| `<SetPoints name="P1" reverse="true" />` | Sets those points. If any can't be set (a train stands over them, they're fixed, or there are no such points or way), the whole press does nothing, its messages included, and the box's sign says why. |
| `<Message text="..." />` | Shows the text in the headset (and the log) |

A reader ignores an element it doesn't know inside a button, so later versions can add more.

## Reaching

A punch box beside the line may be further from the cab window than an arm reaches. OpenBVE VR gives every cab a
**yellow reach board**: grab it and its far end presses route buttons as a fingertip does. RouteBuilder Studio's VR
check says which buttons a driver can reach by hand from the cab window, which need the board, and which neither
reaches.

Used for that check, in metres:
- an arm reaches **0.75 m** past the window opening;
- the board adds **0.8 m** more. It is 1.0 m long, its far end 0.9 m past the fist, and the fist is about 0.1 m short
  of where a fingertip would be.

Where the board hangs in a cab can be set in the train's VR kit (`vr.xml`):
`<ReachBoard position="x,y,z" yaw="deg" conductor="x,y,z" conductoryaw="deg" />`, the handle's place in the driver's car
and in the conductor's car (the car's frame, as the kit's other places), the board hanging down from it flat against a
side wall, `yaw` turning it about the car's up. Without it, it hangs under the driver's side window just behind the
driver, and under the conductor's panel.

## Version history

1. 2026-12-20. Points, conductor's boards, station monitors, interactables with buttons that set points and show
   messages.
