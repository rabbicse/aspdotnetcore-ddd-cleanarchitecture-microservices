// One-shot (mongo-init, compose.ha.yml): makes the MongoDB replica set and KYC's user exist. Idempotent, runs on every
// start of the ha overlay:
//   1. rs0 not initiated yet -> replSetInitiate with every member of MONGO_RS_MEMBERS (the first one preferred as
//      primary); initiated but a member is missing -> replSetReconfig adds it (never removes one).
//   2. waits until there is a primary and every member is PRIMARY or SECONDARY.
//   3. creates the "kyc" user (readWrite on database KYC) or resets its password to KYC_MONGO_PASSWORD, with w=majority.
//
// Environment: MONGO_ROOT_PASSWORD (user "root", created by the image's entrypoint on the first member's first start),
// KYC_MONGO_PASSWORD, MONGO_RS_NAME (default rs0), MONGO_RS_MEMBERS (default mongo:27017,mongo-2:27017,mongo-3:27017).
// Passwords are read from the environment, never logged.

const rsName = process.env.MONGO_RS_NAME || 'rs0';
const members = (process.env.MONGO_RS_MEMBERS || 'mongo:27017,mongo-2:27017,mongo-3:27017').split(',').map(h => h.trim());
const rootPassword = encodeURIComponent(process.env.MONGO_ROOT_PASSWORD || '');
const kycPassword = process.env.KYC_MONGO_PASSWORD || '';
if (!rootPassword || !kycPassword) {
  print('mongo-init: MONGO_ROOT_PASSWORD and KYC_MONGO_PASSWORD must be set');
  quit(1);
}

// mongosh throws on a failed command; this returns { ok: 0, code, errmsg } instead, like the server's reply.
function cmd(db, doc) {
  try {
    // Assigned before returning: mongosh awaits a call in a statement, not one returned straight out of a try block.
    const reply = db.runCommand(doc);
    return reply;
  } catch (e) {
    return { ok: 0, code: e.code, errmsg: e.message };
  }
}

function connectWithRetry(uri, what) {
  let lastError = 'no answer';
  for (let attempt = 1; attempt <= 60; attempt++) {
    try {
      const conn = new Mongo(uri);
      const pong = conn.getDB('admin').runCommand({ ping: 1 });
      if (pong.ok === 1) {
        return conn;
      }
    } catch (e) {
      lastError = e.message;
    }
    sleep(2000);
  }
  print(`mongo-init: cannot reach ${what}: ${lastError}`);
  quit(1);
}

// The first member, directly: before the set exists there is no replica-set view to connect through.
const direct = connectWithRetry(`mongodb://root:${rootPassword}@${members[0]}/admin?directConnection=true&authSource=admin`, members[0]);
const admin = direct.getDB('admin');

let status = cmd(admin, { replSetGetStatus: 1 });
if (status.ok !== 1 && status.code === 94 /* NotYetInitialized */) {
  const config = {
    _id: rsName,
    members: members.map((host, i) => ({ _id: i, host, priority: i === 0 ? 2 : 1 })),
  };
  const res = cmd(admin, { replSetInitiate: config });
  if (res.ok !== 1) {
    print(`mongo-init: replSetInitiate failed: ${res.errmsg}`);
    quit(1);
  }
  print(`mongo-init: initiated ${rsName} with ${members.join(', ')}`);
} else if (status.ok !== 1) {
  print(`mongo-init: replSetGetStatus failed: ${status.errmsg}`);
  quit(1);
} else {
  print(`mongo-init: ${rsName} already initiated`);
}

// From here on through the replica set, so the commands reach the primary wherever it is.
const rs = connectWithRetry(`mongodb://root:${rootPassword}@${members.join(',')}/admin?replicaSet=${rsName}&authSource=admin`, rsName);
const rsAdmin = rs.getDB('admin');

function waitForHealthySet() {
  for (let attempt = 1; ; attempt++) {
    const s = cmd(rsAdmin, { replSetGetStatus: 1 });
    if (s.ok === 1) {
      const states = s.members.map(m => m.stateStr);
      if (states.includes('PRIMARY') && states.every(st => st === 'PRIMARY' || st === 'SECONDARY')) {
        return s;
      }
    }
    if (attempt >= 90) {
      print(`mongo-init: replica set not healthy: ${JSON.stringify(s.members ? s.members.map(m => [m.name, m.stateStr]) : s)}`);
      quit(1);
    }
    sleep(2000);
  }
}

waitForHealthySet();

// Add members that are listed but missing (a member added to MONGO_RS_MEMBERS later). Never removes one.
const conf = cmd(rsAdmin, { replSetGetConfig: 1 }).config;
const known = conf.members.map(m => m.host);
const missing = members.filter(h => !known.includes(h));
if (missing.length > 0) {
  let nextId = Math.max(...conf.members.map(m => m._id)) + 1;
  missing.forEach(host => conf.members.push({ _id: nextId++, host, priority: 1 }));
  conf.version += 1;
  const res = cmd(rsAdmin, { replSetReconfig: conf });
  if (res.ok !== 1) {
    print(`mongo-init: replSetReconfig failed: ${res.errmsg}`);
    quit(1);
  }
  print(`mongo-init: added ${missing.join(', ')}`);
  waitForHealthySet();
}

const roles = [{ role: 'readWrite', db: 'KYC' }];
const writeConcern = { w: 'majority' };
if (rsAdmin.getUser('kyc') === null) {
  rsAdmin.createUser({ user: 'kyc', pwd: kycPassword, roles }, writeConcern);
  print('mongo-init: created user kyc (readWrite on KYC)');
} else {
  rsAdmin.updateUser('kyc', { pwd: kycPassword, roles }, writeConcern);
  print('mongo-init: user kyc up to date');
}

const final = cmd(rsAdmin, { replSetGetStatus: 1 });
print(`mongo-init: ${rsName} ready: ${final.members.map(m => `${m.name} ${m.stateStr}`).join(', ')}`);
