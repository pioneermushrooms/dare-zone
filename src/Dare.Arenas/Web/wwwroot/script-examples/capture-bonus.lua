-- Capture bonus that grows
-- Each flag capture pays the capturing team a bonus, and every capture makes the next one worth more.
-- The bonus goes back to the start at the beginning of each round.
-- Change: START = the first bonus, in flag points.
-- Change: STEP = how much each capture adds to the next bonus.
-- Change: MAX = the bonus never goes above this.

local START = 100
local STEP = 50
local MAX = 1000

local bonus = START

on('flag.captured', function(e)
  -- pay the team that captured
  pay(e.team, bonus)
  announce('Capture! +' .. bonus .. ' for the team. The next one is worth more.')

  -- the next capture is worth a little more, up to the limit
  bonus = math.min(bonus + STEP, MAX)
  text('bonus', 'Next capture bonus: ' .. bonus)
end)

-- back to the start for a new round
on('round.started', function(e)
  bonus = START
  text('bonus', 'Next capture bonus: ' .. bonus)
end)
