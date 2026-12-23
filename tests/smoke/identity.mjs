// A test identity provider: the two documents of OpenID Connect a service needs to check tokens. It runs in a
// container beside the service. smoke.mjs holds the private key and signs the tokens itself.
import {readFileSync} from "node:fs";
import {createServer} from "node:https";

const {ISSUER: issuer, JWKS: jwks} = process.env;
const documents = {
  "/.well-known/openid-configuration": JSON.stringify({
    issuer,
    authorization_endpoint: `${issuer}/authorize`,
    token_endpoint: `${issuer}/token`,
    jwks_uri: `${issuer}/jwks`,
    response_types_supported: ["code"],
    subject_types_supported: ["public"],
    id_token_signing_alg_values_supported: ["RS256"],
  }),
  "/jwks": jwks,
};

createServer({key: readFileSync("/identity/tls.key"), cert: readFileSync("/identity/tls.crt")}, (request, response) => {
  const document = documents[request.url];
  response.writeHead(document ? 200 : 404, {"content-type": "application/json"}).end(document);
}).listen(443);
