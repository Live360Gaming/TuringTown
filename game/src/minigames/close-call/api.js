// Close Call's actions, sent through the hub's Act for the stage the screen shows (GameSession.act). The names and fields
// are the server's CloseCallActions.

export const guess = (session, value) => session.act('guess', {value});
