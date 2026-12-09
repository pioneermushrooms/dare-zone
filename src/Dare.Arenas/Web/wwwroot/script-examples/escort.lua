-- Escort: the attackers push a beacon along a route; the defenders hold it off until time runs out.
-- It moves while attackers are near and no defender is, holds when both are, and after a while with no
-- attacker near rolls back (never past the last checkpoint). A checkpoint resets the clock and moves the
-- spawns up. Reach the end to win; time out with an attacker on it is overtime until they leave.
--
-- The map needs (map editor, Labels):
--   Escort route point   the route, Order 1, 2, 3... (at least 2)
--   Escort spawn         where each team starts: Stage 0 first, Stage 1 after the first checkpoint...
-- Applying an Escort game mode (Game mode tab) sets this up: it puts the beacon you picked in its Graphics
-- step on the map as escort.lvz, saves this script as "escort" with BEACON and HALF filled in, and recycles
-- the arena. To use it by hand, add a map object with id BEACON and set HALF to half its frame's size.
--
-- Change: the teams, the beacon's object id, speeds, the checkpoints (route numbers) and the times.

local ATTACK, DEFEND = 0, 1
local BEACON = 31000          -- the beacon's map object id (escort.lvz)
local HALF = 72               -- half the beacon's frame size in pixels, so it sits centred on the route
local RADIUS = 160            -- pixels: how near a pilot must be to push or block
local SPEED = 40              -- pixels a second with one attacker pushing
local MORE_PUSHERS = 0.25     -- each extra attacker adds this much speed, up to 3 attackers
local ROLLBACK_AFTER = 10     -- seconds with no attacker near before the beacon rolls back
local ROLLBACK_SPEED = 20     -- pixels a second
local ROUND_SECONDS = 300     -- the attackers' time
local CHECKPOINT_SECONDS = 120 -- the clock at each checkpoint
local CHECKPOINTS = {}        -- route numbers that are checkpoints; empty: a third and two thirds of the way
local SPECTATOR = 8

local route, length, marks = {}, {}, {}
local s = nil                 -- the round: { dist, stage, idle, overtime }

local function team_name(t) return t == ATTACK and 'Attackers' or 'Defenders' end

-- the route's points and the distance along it to each
local function load_route()
  route, length, marks = {}, {}, {}
  for _, p in ipairs(points('route')) do route[#route + 1] = p end
  if #route < 2 then return false end
  length[1] = 0
  for i = 2, #route do
    local dx, dy = route[i].x - route[i - 1].x, route[i].y - route[i - 1].y
    length[i] = length[i - 1] + math.sqrt(dx * dx + dy * dy)
  end
  local list = CHECKPOINTS
  if #list == 0 then list = { math.max(2, math.floor(#route / 3 + 0.5)), math.max(2, math.floor(#route * 2 / 3 + 0.5)) } end
  for _, n in ipairs(list) do
    if n > 1 and n < #route and (#marks == 0 or length[n] > marks[#marks]) then marks[#marks + 1] = length[n] end
  end
  return true
end

-- where the beacon is at distance d along the route
local function at(d)
  for i = 2, #route do
    if d <= length[i] then
      local f = (d - length[i - 1]) / math.max(1, length[i] - length[i - 1])
      return math.floor(route[i - 1].x + (route[i].x - route[i - 1].x) * f + 0.5),
             math.floor(route[i - 1].y + (route[i].y - route[i - 1].y) * f + 0.5)
    end
  end
  return route[#route].x, route[#route].y
end

-- a side's spawn for a stage: that number, or the highest one below it
local function spawn(team, stage)
  local best = nil
  for _, p in ipairs(points('stage')) do
    local n = p.index or 0
    if p.team == team and n <= stage and (best == nil or n > (best.index or 0)) then best = p end
  end
  return best
end

local function send_to_spawn(p)
  if p.ship == SPECTATOR or (p.team ~= ATTACK and p.team ~= DEFEND) then return end
  local sp = spawn(p.team, s and s.stage or 0)
  if sp then warp(p, sp.x, sp.y) end
end

-- the pilot with this id, as they are after `delay` seconds, to their side's spawn (if they are still here)
local function spawn_later(id, delay)
  after(delay, function()
    if not s then return end
    for _, p in ipairs(players()) do
      if p.id == id then send_to_spawn(p) return end
    end
  end)
end

-- the beacon's middle to x, y: map objects are placed by their top-left corner
local function place(x, y, seconds)
  move_object(BEACON, math.max(0, x - HALF), math.max(0, y - HALF), seconds)
end

local function show()
  local pct = math.floor(s.dist / length[#route] * 100)
  local line = 'Beacon ' .. pct .. '%  Checkpoint ' .. (s.stage) .. '/' .. #marks
  if s.overtime then line = line .. '  OVERTIME' end
  text('escort', line)
end

local function start_round()
  if not load_route() then
    log('Escort needs at least 2 Escort route point labels on the map (map editor, Labels)')
    s = nil
    return
  end
  s = { dist = 0, stage = 0, idle = 0, overtime = false }
  place(route[1].x, route[1].y, 0)
  -- 30 warps a second: the arena allows 40 (more are dropped), so big rounds start over a few seconds
  for i, p in ipairs(players()) do
    if i <= 30 then send_to_spawn(p) else spawn_later(p.id, math.floor((i - 1) / 30)) end
  end
  timer('escort'):start(ROUND_SECONDS, 'Escort')
  announce('Escort: ' .. team_name(ATTACK) .. ', push the beacon to the end!')
  show()
end

local function finish(team, why)
  timer('escort'):stop()
  text('escort', nil)
  s = nil
  win(team, why)
  -- the next round: the game starts one (round.started) when the arena has round times; else in 10 seconds
  after(10, function() if not s then start_round() end end)
end

-- once a second: who is near the beacon, and where it goes
every(1, function()
  if not s then return end
  local bx, by = at(s.dist)
  local attackers, defenders = 0, 0
  for _, p in ipairs(players()) do
    if p.ship ~= SPECTATOR then
      local dx, dy = p.x - bx, p.y - by
      if dx * dx + dy * dy <= RADIUS * RADIUS then
        if p.team == ATTACK then attackers = attackers + 1 elseif p.team == DEFEND then defenders = defenders + 1 end
      end
    end
  end

  if s.overtime and attackers == 0 then
    finish(DEFEND, team_name(DEFEND) .. ' held the beacon!')
    return
  end

  local floor = s.stage > 0 and marks[s.stage] or 0
  if attackers > 0 then s.idle = 0 else s.idle = s.idle + 1 end
  if attackers > 0 and defenders == 0 then
    s.dist = s.dist + SPEED * (1 + MORE_PUSHERS * (math.min(attackers, 3) - 1))
  elseif attackers == 0 and s.idle > ROLLBACK_AFTER then
    s.dist = math.max(floor, s.dist - ROLLBACK_SPEED)
  end

  if s.dist >= length[#route] then
    s.dist = length[#route]
    place(route[#route].x, route[#route].y, 1)
    finish(ATTACK, team_name(ATTACK) .. ' delivered the beacon!')
    return
  end
  if marks[s.stage + 1] and s.dist >= marks[s.stage + 1] then
    s.stage = s.stage + 1
    s.overtime = false
    timer('escort'):start(CHECKPOINT_SECONDS, 'Escort')
    announce('Checkpoint ' .. s.stage .. ' reached! The clock is reset and the spawns move up.')
  end
  local x, y = at(s.dist)
  place(x, y, 1)
  show()
end)

on('round.started', function() start_round() end)

on('timer.ended:escort', function()
  if not s then return end
  local bx, by = at(s.dist)
  for _, p in ipairs(players()) do
    local dx, dy = p.x - bx, p.y - by
    if p.team == ATTACK and p.ship ~= SPECTATOR and dx * dx + dy * dy <= RADIUS * RADIUS then
      s.overtime = true
      announce('Overtime! The beacon is contested.')
      show()
      return
    end
  end
  finish(DEFEND, team_name(DEFEND) .. ' held the beacon!')
end)

-- a pilot who dies comes back at their side's spawn for this stage, once the game has put them back in
on('pilot.killed', function(e)
  if not s or not e.killed then return end
  spawn_later(e.killed.id, (tonumber(setting('Kill', 'EnterDelay')) or 500) / 100 + 0.5)
end)

-- a pilot who comes in, or changes ship or team, mid-round: to their side's spawn for this stage
on('pilot.entered', function(e) if s and e.pilot then spawn_later(e.pilot.id, 1) end end)
on('pilot.ship', function(e) if s and e.pilot then spawn_later(e.pilot.id, 1) end end)

-- loaded mid-round (or with no rounds): start now
start_round()
