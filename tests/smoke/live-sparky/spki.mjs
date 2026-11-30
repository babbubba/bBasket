import {X509Certificate,createHash} from 'node:crypto';import {readFileSync} from 'node:fs';
const c=new X509Certificate(readFileSync(process.argv[2]));
console.log(createHash('sha256').update(c.publicKey.export({type:'spki',format:'der'})).digest('base64'));
