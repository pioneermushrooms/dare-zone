-- Weekly season ladder
-- Counts wins for each pilot, shows the top ten on screen, and starts a new season every week.
-- Pilots must be logged in to have their wins saved. The ladder text refreshes once a minute.
-- Change: LADDER_SIZE = how many pilots the ladder shows (1 to 15).
-- Change: SEASON_DAYS = how long a season lasts, in days.

local LADDER_SIZE = 10
if LADDER_SIZE > 15 then LADDER_SIZE = 15 end   -- more lines would pass the 20 HUD updates a second
if LADDER_SIZE < 1 then LADDER_SIZE = 1 end
local SEASON_DAYS = 7

-- the first time the script runs, a season starts now
arena.data.season = arena.data.season or 1
arena.data.season_ends = arena.data.season_ends or (now() + SEASON_DAYS * 86400)

-- a win for the pilots on the winning team who are here when the round ends
on('round.won', function(e)
  for _, p in ipairs(players()) do
    if p.team == e.team then
      p.data.wins = (p.data.wins or 0) + 1
    end
  end
end)

-- draw the ladder: a title line, then one line for each place (each line is short enough to show in full)
local function show_ladder()
  text('ladder0', 'Season ' .. arena.data.season .. ' wins')
  local rows = top('wins', LADDER_SIZE)
  for i = 1, LADDER_SIZE do
    local row = rows[i]
    if row then
      text('ladder' .. i, i .. '. ' .. string.sub(row.name, 1, 24) .. ' ' .. row.value)
    else
      text('ladder' .. i, nil)   -- nobody in this place: take the line off the screen
    end
  end
end

-- once a minute: end the season if its time is up, then redraw
every(60, function()
  if now() > arena.data.season_ends then
    for_each_pilot_data(function(data, name)
      data.wins = 0       -- everyone starts again from zero
    end)
    arena.data.season = arena.data.season + 1
    arena.data.season_ends = now() + SEASON_DAYS * 86400
    announce('A new season begins: season ' .. arena.data.season)
  end
  show_ladder()
end)
show_ladder()   -- and once now, so the ladder is on screen as soon as the script starts
