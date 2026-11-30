// 037-dos-pasos (SCRUM-131): la verificacion en dos pasos al iniciar sesion. verificationCodes admite el proposito
// loginTwoStep (el codigo que llega al correo despues de la contrasena) y users documenta twoStepEnabled (opcional;
// sin el campo, la cuenta no la usa). El validador se repite completo porque collMod lo reemplaza.
// Idempotente: se puede correr N veces despues de 036-indicadores.js. Catalogo canonico: docs/modelo-datos.md.

const SCRIPT_ID = '037-dos-pasos';
const SCHEMA_VERSION = 37;

function ensureCollection(name, validator) {
  const options = { validator: validator, validationLevel: 'strict', validationAction: 'error' };
  if (db.getCollectionNames().includes(name)) {
    db.runCommand(Object.assign({ collMod: name }, options));
  } else {
    db.createCollection(name, options);
  }
}

const date = { bsonType: 'date' };
const schemaVersion = { bsonType: 'int', minimum: 1 };

ensureCollection('users', {
  $jsonSchema: {
    bsonType: 'object',
    required: ['_id', 'communityId', 'email', 'emailNormalized', 'passwordHash', 'fullName', 'status',
      'consents', 'roles', 'schemaVersion', 'createdAt', 'updatedAt'],
    properties: {
      communityId: { bsonType: 'objectId' },
      email: { bsonType: 'string', minLength: 3, maxLength: 254 },
      emailNormalized: { bsonType: 'string', minLength: 3, maxLength: 254 },
      passwordHash: { bsonType: 'string', minLength: 20, maxLength: 512 },
      fullName: { bsonType: 'string', minLength: 2, maxLength: 120 },
      status: { enum: ['pendingVerification', 'active', 'suspended'] },
      emailVerifiedAt: date,
      consents: {
        bsonType: 'object',
        required: ['termsVersion', 'privacyVersion', 'acceptedAt'],
        properties: {
          termsVersion: { bsonType: 'string', maxLength: 20 },
          privacyVersion: { bsonType: 'string', maxLength: 20 },
          acceptedAt: date,
        },
      },
      roles: { bsonType: 'array', minItems: 1, maxItems: 3, uniqueItems: true, items: { enum: ['student', 'admin'] } },
      twoStepEnabled: { bsonType: 'bool' },
      schemaVersion: schemaVersion,
      createdAt: date,
      updatedAt: date,
    },
  },
});

ensureCollection('verificationCodes', {
  $jsonSchema: {
    bsonType: 'object',
    required: ['_id', 'userId', 'purpose', 'codeHash', 'attempts', 'lastSentAt', 'expiresAt', 'schemaVersion', 'createdAt'],
    properties: {
      userId: { bsonType: 'objectId' },
      purpose: { enum: ['emailVerification', 'passwordReset', 'loginTwoStep'] },
      codeHash: { bsonType: 'string', minLength: 32, maxLength: 128 },
      attempts: { bsonType: 'int', minimum: 0 },
      lastSentAt: date,
      expiresAt: date,
      schemaVersion: schemaVersion,
      createdAt: date,
    },
  },
});

db.getCollection('_meta').updateOne(
  { _id: 'schema' },
  {
    $max: { version: NumberInt(SCHEMA_VERSION) },
    $addToSet: { applied: SCRIPT_ID },
    $set: { updatedAt: new Date() },
  },
  { upsert: true },
);
