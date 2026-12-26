// Turing Town's actions, sent through the hub's Act for the stage the screen shows (GameSession.act). Each resolves when
// the server took it and rejects with the server's words when it did not. The names and fields are the server's
// TuringTownActions.

export const submitAnswer = (session, text) => session.act('answer', {text});
export const pickCard = (session, cardId) => session.act('pick', {cardId});
export const sendChat = (session, text) => session.act('chat.send', {text});
