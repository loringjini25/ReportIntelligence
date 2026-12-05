"use strict";
document.querySelectorAll("code[data-language]").forEach(code => {
    const source = code.textContent;
    const tokens = /("(?:[^"\\]|\\.)*"|'[^'\r\n]*'|\b(?:VAR|RETURN|CALCULATE|SUM|DIVIDE|SELECT|FROM|WHERE|JOIN|GROUP|BY|let|in|each|table|measure|column|relationship|IIf|Switch|Lookup|CountDistinct)\b)/gi;
    let cursor = 0;
    for (const match of source.matchAll(tokens)) {
        code.appendChild(document.createTextNode(""));
        if (cursor === 0) code.replaceChildren();
        code.appendChild(document.createTextNode(source.slice(cursor, match.index)));
        const span = document.createElement("span"); span.className = "code-token"; span.textContent = match[0]; code.appendChild(span);
        cursor = match.index + match[0].length;
    }
    if (cursor > 0) code.appendChild(document.createTextNode(source.slice(cursor)));
});
document.getElementById("code-search")?.addEventListener("input", event => {
    const term = event.target.value.toLocaleLowerCase();
    document.querySelectorAll(".code-component").forEach(item => { item.hidden = !item.textContent.toLocaleLowerCase().includes(term); });
});
