// What the tower says to the page.
mergeInto(LibraryManager.library, {
  // where things stand, a few times a second: the check script reads window.crowdTower
  CrowdTowerState: function (json) { window.crowdTower = JSON.parse(UTF8ToString(json)); },
  // whether the visitor asked their system for less motion
  CrowdTowerCalm: function () { return matchMedia('(prefers-reduced-motion: reduce)').matches ? 1 : 0; },
  // the pointer is on a person who will answer a click: show the hand
  CrowdTowerPoint: function (on) { document.getElementById('scene').style.cursor = on ? 'pointer' : ''; },
  // the view has left the opening view (or is back): Reset can be pressed, or is dimmed
  CrowdTowerAway: function (on) { document.getElementById('reset').disabled = !on; },
});
