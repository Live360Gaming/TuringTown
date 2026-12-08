// Shout Out's actions, sent through the hub's Act for the stage the screen shows (GameSession.act). The names and fields
// are the server's ShoutOutActions.

export const chooseCategories = (session, categoryIds) => session.act('categories', {categoryIds});
export const buzz = session => session.act('buzz');
export const answer = (session, optionId) => session.act('answer', {optionId});
