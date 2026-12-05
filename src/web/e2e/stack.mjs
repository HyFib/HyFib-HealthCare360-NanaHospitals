// Starts, restarts from empty and stops the real HC360 stacks the end-to-end tests run against (lib/stack.mjs,
// README.md). From src/web:
//
//   node e2e/stack.mjs up <name> <slot>      a server of its own on an empty database, seeded as it starts
//   node e2e/stack.mjs fresh <name>          the same instance from an empty database again, the clock at now
//   node e2e/stack.mjs down <name>           stops its server, Redis and PostgreSQL (the logs stay)
//   node e2e/stack.mjs status <name>

import { down, fresh, status, up } from './lib/stack.mjs';

const [command, name, slot] = process.argv.slice(2);
if (!name || !['up', 'fresh', 'down', 'status'].includes(command) || (command === 'up' && !/^\d+$/.test(slot ?? ''))) {
  console.error('Usage: node e2e/stack.mjs up <name> <slot> | fresh <name> | down <name> | status <name>');
  process.exit(2);
}
if (command === 'up') {
  const { instance, seconds } = await up(name, Number(slot));
  console.log(
    `${name}: ready in ${seconds} s at ${instance.staff} (portal ${instance.portal}, database ${instance.db})`,
  );
} else if (command === 'fresh') {
  const { instance, seconds } = await fresh(name);
  console.log(`${name}: ready again from an empty database in ${seconds} s at ${instance.staff}`);
} else if (command === 'down') {
  await down(name);
  console.log(`${name}: stopped`);
} else {
  console.log(JSON.stringify(await status(name), null, 2));
}
