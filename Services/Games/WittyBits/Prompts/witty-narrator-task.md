version: 1

<prompt>{{prompt}}</prompt>
<answers>{{answers}}</answers>
<said>{{said}}</said>

Write your line for each answer in <answers>, as if that one became the room's favourite. <said> holds your lines from earlier tonight: do not repeat them, and do not start the same way. Reply with JSON only: {"lines": [{"id": "<answer id>", "line": "<your line, or empty>"}]}, one entry per answer.
