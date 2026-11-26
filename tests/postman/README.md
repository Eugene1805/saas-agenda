# Pruebas Postman y Newman (`saas-agenda`)

## Importar en Postman Desktop / VS Code

1. Levanta el servicio y PostgreSQL desde `saas-agenda/` (configurando `JWT_PUBLIC_KEY_PEM` en `.env` con la clave pública RSA exportada de `saas-identity`):

```powershell
docker compose up -d --build
```

2. Genera un entorno temporal con tokens RS256 firmados con tu clave privada de prueba local:

```powershell
node tests/postman/mint-rs256-tokens.mjs `
  --private-key ..\jwt-private.pem `
  --base-url http://127.0.0.1:8083 `
  --out tests/postman/.tmp-agenda-env.json
```

3. Importa `Vital.Agenda.postman_collection.json` y el archivo `.tmp-agenda-env.json` generado (nunca comitear archivos con tokens activos).

## Ejecutar con Newman en Docker (sin instalar Newman global)

```powershell
docker run --rm --network saas-agenda_default `
  -v "${PWD}/tests/postman:/etc/newman:ro" `
  postman/newman:alpine run /etc/newman/Vital.Agenda.postman_collection.json `
  -e /etc/newman/.tmp-agenda-env.json
```
