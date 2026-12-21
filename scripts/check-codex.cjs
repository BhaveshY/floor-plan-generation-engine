// Check discovery through Codex itself from an unrelated workspace. No model request.
"use strict";
const { spawn } = require("node:child_process");
const { realpathSync } = require("node:fs");
const path = require("node:path");
const { createInterface } = require("node:readline");
const assert = require("node:assert/strict");

const expected = realpathSync(path.resolve(process.argv[2], "SKILL.md"));
const command = process.argv[3] ? [process.execPath, process.argv[3]] : ["codex"];
const server = spawn(command[0], [...command.slice(1), "app-server", "--listen", "stdio://"],
  { stdio: ["pipe", "pipe", "inherit"] });
const send = message => server.stdin.write(JSON.stringify(message) + "\n");
const timeout = setTimeout(() => {
  server.kill();
  throw new Error("Codex did not return its skill list");
}, 45000);
let found = false;
server.on("exit", () => {
  clearTimeout(timeout);
  assert.ok(found, "Codex exited before discovering plan-studio");
});

createInterface({ input: server.stdout }).on("line", line => {
  const reply = JSON.parse(line);
  if (reply.id === 1) {
    assert.ifError(reply.error);
    send({ method: "initialized" });
    send({ id: 2, method: "skills/list", params: { cwds: [process.cwd()], forceReload: true } });
  }
  if (reply.id === 2) {
    server.stdin.end();
    assert.ifError(reply.error);
    const matches = reply.result.data.flatMap(entry => entry.skills)
      .filter(skill => skill.name === "plan-studio" && skill.enabled && skill.scope === "user");
    assert.equal(matches.length, 1, "Expected one enabled user skill");
    assert.equal(realpathSync(matches[0].path), expected);
    const metadata = matches[0].interface;
    assert.equal(metadata.displayName, "Plan Studio by EBA");
    for (const icon of [metadata.iconSmall, metadata.iconLarge]) {
      assert.equal(realpathSync(icon), realpathSync(path.join(process.argv[2], "assets/mark.svg")));
    }
    found = true;
    console.log("Codex found the installed Plan Studio by EBA skill and both icons outside the checkout.");
  }
});
send({ id: 1, method: "initialize", params: { clientInfo: { name: "plan_studio", version: "1" } } });
