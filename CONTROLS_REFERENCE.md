# Explorator — Controls & Keybindings Reference (GDO v1.0)

> **Input Stack:** Unity New Input System (`UnityEngine.InputSystem`)  
> **In-Game Overlay:** Press **`H`** at any time during Play Mode to toggle the full in-game Controls Reference Overlay. Press **`F1`** to toggle the live Telemetry HUD.  
> **Scope Note:** Strictly aligned 1:1 with the active codebase and **Game Design Overview (GDO) v1.0 (Sections 1–6)**. Section 7 (Gadgets & Tactical Equipment) remains reserved with zero concrete gadget keybinds.

---

## 1. Camera, Mouse Look, Cursor & 2-Player Co-op Session

| Input | Action | Notes |
|---|---|---|
| **Mouse Move** | Over-the-Shoulder (OTS) Camera Look | Unrestricted `360°` yaw & clamped pitch when cursor is locked; includes spring-arm wall avoidance |
| **`Esc`** | Toggle Mouse Cursor Lock / Free Cursor | Releases cursor for Unity Editor / inspection; press `Esc` again or click `LMB` to re-lock |
| **`LMB` (Left Mouse Button)** | Re-Lock Mouse Cursor | Active whenever the cursor is unlocked |
| **`Left Arrow` / `Right Arrow`** | Fallback Horizontal Camera Yaw | Accessibility keyboard camera turn |
| **`F2`** | Toggle Session Mode (`Single-Player` ↔ `2-Player Co-op`) | Runtime session toggle without scene reload (max 2 operatives) |
| **`Tab`** | **Switch Active Local Operative (`Player 1` ↔ `Player 2`)** | Switches OTS camera, reticle, minimap center, and player input between P1 and P2 in `TwoPlayerCoop` mode. Inactive operative stays parked safely in their current stance, cover, or First Aid state |

---

## 2. Ground Locomotion & Movement Acoustic Profiles (GDO Section 2 & 2.2)

| Input | Action | Acoustic & Tactical Profile |
|---|---|---|
| **`W` / `A` / `S` / `D`** | Camera-Relative Movement | Snappy ground acceleration, braking, counter-strafe reversal, and mid-air steering |
| **`Left Shift` (Hold)** | Sprint / Run | Maximum speed, **Very High** acoustic radius. **Hard-blocked** while a Lower Limb (Legs) injury is active. While Prone with clear overhead space, cleanly rises into Sprint |
| *(Default movement)* | Standard Walk | Moderate speed, **Medium** acoustic radius |
| **`Left Alt` (Hold)** | Stealth / Slow Walk Throttle | Low movement speed, **Minimal** (near-silent) acoustic emission |
| **`Left Ctrl` / `Right Ctrl` (Tap on flat ground)** | Toggle Crouch / Standing Stance | Stealth crouched profile; lowered pelvis & reduced visibility. *(When hanging on a ledge/pipe or approaching an elevated roof edge, `Ctrl` performs vertical descent instead of toggling crouch)* |
| **`X`** | **Toggle Prone / Low Crawl (`StealthProneCrawl`)** | Ultra-low grounded posture (`0.55m` capsule) fitting beneath low barriers/underpasses (`0.85m`); `0` noise when stationary, ultra-low noise when crawling; lowered AI visual perception target; mandatory overhead clearance check before rising; strictly disallowed while hanging on pipes/ledges |

---

## 3. Tactical Parkour, Pipes & Vertical Ledge Traversal (GDO Section 2.1)

> **Injury Enforcement (GDO Section 3):** An active **Lower Limb (Legs)** injury completely blocks jumping, low-obstacle vaulting, high-wall/ledge grabbing, pipe mounting, and ledge jumps. An active **Upper Limb (Arms)** injury reduces pipe/ledge climb speed and increases traversal clatter noise.

### Ground / Airborne Initiation
| Input | Action | Behavior |
|---|---|---|
| **`Space` (Tap)** | Tactical Jump / Low-Obstacle Vault | Jumps in open space or cleanly vaults waist-high low cover/obstacles. While Prone with clear overhead space (and healthy legs), cleanly rises out of Prone |
| **`Space` (Hold)** | Grab High Wall / Ledge OR Mount Pipe | Approaching a high wall/ledge grabs and hangs (`LedgeHang`); approaching a vertical pipe mounts (`VerticalPipeClimb`); under an overhead horizontal pipe clings in full arm-and-leg wrap (`OverheadPipeCrawl`) |
| **`E`** | Context Traversal Interact | Manually engage nearest valid climbable anchor within grab reach |

### Vertical & Overhead Horizontal Pipes
| Input | Action | Behavior |
|---|---|---|
| **`W` / `S`** | Climb / Crawl Along Pipe | `W`/`S` climbs up/down vertical pipes (clamped safely at pipe top/bottom caps) or crawls forward/backward along overhead horizontal pipes in full arm-and-leg wrap pose |
| **`Space` or `W + Space`** *(Near top of Vertical Pipe)* | Pipe-to-Wall Top-Out Mantle | Climbs cleanly onto the walkable top surface of an adjacent wall or roof (`PipeToWallTopOut`) |
| **`A + Space` / `D + Space`** *(On Vertical Pipe)* | Pipe-to-Ledge Jump | Leaps sideways from a vertical pipe onto an adjacent architectural ledge (`LedgeHang`) |
| **`Space` (Fresh Re-Press)** or **`Ctrl`** | Dismount Pipe | Cleanly detaches from vertical or overhead horizontal pipes with separation & re-grab cooldown |

### High Walls & Architectural Ledges (`LedgeHang`)
| Input | Action | Behavior |
|---|---|---|
| **`A` / `D`** | Sideways Ledge Shimmy | Clamped inside solid wall bounds (`[sMin, sMax]`); slow shimmy is near-silent, holding `Left Shift` shimmies rapidly with audible clatter. Continuously holding `A`/`D` at an unobstructed 90° corner automatically wraps around (`LedgeCornerWrap`) |
| **`A + Space` / `D + Space`** | Horizontal Ledge-to-Ledge Jump | Prioritized horizontal leap across a gap to a catchable left/right ledge |
| **`S + Space`** | Backward Ledge Jump | Athletic kick-off backward across a gap onto an opposing ledge or pipe behind the character |
| **`Space` or `W + Space`** | Upward Ledge Jump → Top-Out Mantle | Leaps up to an overhead ledge directly above; if none exists, climbs onto the walkable top surface (`HighWallTopOut`) |

### Deterministic `Control` (`Ctrl`) Vertical Ledge Descent
| Input | Action | Behavior |
|---|---|---|
| **Approach Elevated Edge + Hold `Ctrl`** | Top-Down Edge Mount (`LedgeTopEdgeMount`) | Rotates to face the wall, climbs down over a roof/wall/shelf edge, and hangs cleanly in `LedgeHang` (latches `Ctrl` so you never accidentally drop immediately) |
| **`Ctrl` (Tap while in `LedgeHang`)** | Single-Tier Drop & Catch (`LedgeDropToLower`) | Releases upper ledge and automatically catches a lower ledge directly below (falls to ground if none in reach) |
| **`Ctrl` (Hold while in `LedgeHang`)** | Full Bypass Drop (`BypassLedgeCatch`) | Releases current ledge and drops straight to the ground, ignoring all intermediate lower ledges |

---

## 4. Cover System, Dynamic Height Matching & Camera-Directed Transfer (GDO Section 2.1)

> **Dynamic Cover Height Matching (Zero Protrusion):** While attached to cover, the operative continuously samples exact local cover height (`CoverHighStand` upright for cover `>= 1.55m`; `CoverLowCrouch` compressed strictly below `coverTopY - coverHeadSafetyMargin` for low `~1.0m` and extra-low `~0.75m` cover), smoothly ducking across stepped walls and lowering AI visibility anchors so guards cannot spot you over cover unless you actively peek.

| Input | Action | Behavior |
|---|---|---|
| **`C`** | Attach / Detach Cover | Contextually snaps to nearby High, Low, or Extra-Low Cover (auto-matching local cover height) |
| **`A` / `D`** *(While in Cover)* | Smooth Lateral Cover Movement & Turning | Moves smoothly along cover clamped inside `[coverEdgeSafeInset, L - coverEdgeSafeInset]`; automatically turns body Left (`A`) or Right (`D`) and preserves facing when idle; seamlessly transitions across contiguous stepped/angled walls (slowed by Lower Limb injury) |
| **`Space`** or **`V`** *(While in Cover aiming at highlighted cover)* | **Camera-Directed Auto Cover-to-Cover (`CoverToCoverMove`)** | Aim the OTS camera at another cover within range (`maxCoverToCoverRange`) to highlight it with a chevron prompt, then press **`Space`** (or **`V`**) to move automatically in a low concealed posture and snap cleanly at its matched height (speed capped by Lower Limb injury; emits `coverToCoverNoiseRadius`) |
| **`Q` (Hold in Cover)** | Lean / Peek Left | Upper-body lateral peek left around cover corner for spotting, Manual Tagging, or aiming |
| **`Z` (Hold in Cover)** | Lean / Peek Right | Upper-body lateral peek right around cover corner |
| **`R` (Hold in Low Cover)** | Vertical Peek Over Cover | Peeks over top edge of low cover |

---

## 5. Combat, Minimap Situational Awareness, Manual Tagging & Neutralization (GDO Sections 4.2, 4.3, 4.4 & 5)

> **Team-Synchronized Dual Minimap Visibility Rules (No Free Radar / Zero X-Ray Vision):**
> - **Transient Shared Direct Line-of-Sight (Untagged Enemies — `P1 | P2` Bitmask):** Whenever **either** Player 1 or Player 2 looks directly at an untagged enemy within range (`directSightMinimapMaxRange`) and inside their active 3D look cone (`directSightMinimapHalfAngleDeg`) with **strictly unobstructed Line-of-Sight** (never through solid walls/cover), the enemy's icon and real-time FOV cone appear transiently on **both** operatives' minimaps (amber/translucent marker). In 2-Player Co-op, if Player 2 watches an untagged guard from an overlook while Player 1 is behind a solid wall, Player 1 immediately sees that guard and their live FOV cone on Player 1's minimap (and vice versa). The instant **both** operatives lose unobstructed Line-of-Sight, the untagged enemy immediately disappears from both minimaps.
> - **Persistent Manual Tagging (`T` / `MMB`):** Manually spotting and tagging an enemy promotes them to a **persistent locked marker** (solid red marker with white lock outline) whose icon and real-time FOV cone remain visible on **both** operatives' minimaps even when neither player has Line-of-Sight (behind walls or looking away).

| Input | Action | Behavior |
|---|---|---|
| **`T`** or **`MMB` (Middle Mouse Button)** | **Persistent Manual Target Tagging** | Traces along the exact center-screen reticle ray (with unobstructed eye-LoS validation). Promotes the spotted enemy to a persistent locked minimap icon + real-time FOV cone shared across 2-Player Co-op |
| *(Direct Look — No Key)* | **Shared 2P Direct-Sight Projection** | Looking directly at an untagged enemy in clear, unobstructed sight transiently projects their icon and live FOV cone onto **both** operatives' minimaps in real time until both players lose sight |
| **`K`** | Non-Lethal Neutralization (Stun / KO) | Silent knockout on nearest active enemy within 3m; zero bloodshed; temporary unconsciousness unless discovered and woken by another guard |
| **`L`** | Lethal Neutralization (Kill) | Permanent removal of nearest active enemy within 3m; spawns persistent floor blood markers detectable by patrolling AI vision cones |

---

## 6. Locational Injuries & Combat First Aid (GDO Sections 3 & 6)

> There is **no global health bar**. Gunshots and high falls apply discrete injuries to **Lower Limbs (Legs)** or **Upper Limbs (Arms)**.
> - **Lower Limb Injury + Prone:** Prone crawling (`X`) remains **enabled** (at reduced speed) even when legs are injured so you can still crawl behind cover to perform First Aid.
> - **Upper Limb Injury + Prone:** Crawling relies on arms/elbows, so Upper Limb injuries slow prone crawl speed and increase localized crawl noise.

| Input | Action | Behavior |
|---|---|---|
| **`F`** | **Combat First Aid (Solo Healing Behind Cover)** | Retreat behind safe cover (`C`)—either **Crouched** or **Prone**—and press **`F`** to begin bandaging an active Lower Limb or Upper Limb injury. The operative is completely defenseless during First Aid; moving (`WASD`), jumping (`Space`), detaching cover (`C`), or pressing `F` again cancels recovery. Full completion restores all locked capabilities |
| **`F`** *(In 2P Co-op, controlling healthy partner near injured operative behind cover)* | **2-Player Co-op Medical Support** | Initiates or joins accelerated partner-assisted First Aid behind cover, shortening recovery duration per GDO Section 6 |

---

## 7. 2-Player Co-op Specific Actions (GDO Section 6)

| Input | Action | Behavior |
|---|---|---|
| **`F2`** | Toggle Single-Player ↔ 2-Player Co-op | Spawns/syncs Player 2 operative |
| **`Tab`** | Switch Active Operative (`Player 1` ↔ `Player 2`) | Transfers camera and input cleanly while keeping the parked partner's 3D look direction and Direct Line-of-Sight minimap spotting active simultaneously |
| *(Automatic in 2P Co-op)* | **Shared Team Line-of-Sight Minimap Telemetry** | Untagged enemies seen unobstructed by either Player 1 or Player 2 (`DirectSightBitmask != 0`) automatically project their icon & live FOV cone onto both players' minimaps in real time |
| **`B`** | **2P Co-op Vertical Boost** | When both operatives stand at a designated high Co-op Boost wall/ledge (Station 2), elevates the partner onto the unreachable high ledge |
| **`F`** *(Beside injured partner behind cover)* | **2P Co-op Medical Support** | Accelerates partner's Combat First Aid behind cover |
| **`K` / `L`** *(Coordinated across P1 & P2)* | Synchronous Radio Elimination | Neutralizing two conversing guards within the configured synchronous window avoids triggering an interrupted-dialogue alert |

---

## 8. Mechanic Gym Teleports, Resets & Diagnostic Overlays

| Input | Action | Notes |
|---|---|---|
| **`H`** | Toggle In-Game Controls Reference Overlay | Displays/hides this complete controls reference in-game |
| **`F1`** | Toggle Diagnostic Telemetry HUD | Displays HSM state, acoustic radii, limb injuries, AI LOD tiers, spatial cells, pools, and HQ check-in countdowns |
| **`0`** | Teleport to Central Hub & Core Loop Arena | Also includes the 5-stage Tactical Traversal Gauntlet directly beside spawn |
| **`1`** | Teleport to Station 1 | Locomotion & Movement Acoustic Profiles (GDO Sec 2.2) |
| **`2`** | Teleport to Station 2 | Vertical Traversal, Pipes, Ledges & Co-op Boost (GDO Sec 2.1 & 6) |
| **`3`** | Teleport to Station 3 | Cover System & Peeking (GDO Sec 2.1) |
| **`4`** | Teleport to Station 4 | Locational Injury System & Combat First Aid (GDO Sec 3 & 6) |
| **`5`** | Teleport to Station 5 | Acoustics, Solid Wall Occlusion & Corridor Propagation (GDO Sec 4.1) |
| **`6`** | Teleport to Station 6 | Lethal vs. Non-Lethal Neutralization Aftermath (GDO Sec 4.2) |
| **`7`** | Teleport to Station 7 | Living AI Communication Network & HQ Check-Ins (GDO Sec 4.3 & 4.4) |
| **`8`** | Teleport to Station 8 | Topography-Only Minimap & Manual Tagging (GDO Sec 5) |
| **`F4`** | Reset Active Station | Deterministic zero-GC reset of current station |
| **`F5`** | Full Mechanic Gym Reset | Deterministic zero-GC reset of all stations, agents, blood markers, and tags |
| **`F8`** | Spawn Station 8 Reinforcements | Spawns untagged reserve guards to verify earned-information minimap rules |
| **`[` / `]`** | Halve / Double Debug Time-Scale (`1x` – `10x`) | Accelerates HQ check-in and unconscious timers for fast verification |
