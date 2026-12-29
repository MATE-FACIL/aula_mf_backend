# Correo del aula por el hosting

El backend está en Render y su plan gratuito bloquea los puertos de correo (SMTP 25, 465 y 587). Por eso el envío pasa
por un PHP en el cPanel. **Solo se encarga del correo**: registro, examen, informe y panel siguen en el backend.

```
Termina el examen → backend (Render) → HTTPS → formularios.excelsius.biz/api/aula.php (cPanel)
                  → correo al padre con el PDF + copia oculta a informes@
```

- Sale solo cuando el alumno termina su examen, o unos 2 minutos después de que se le acabe el tiempo si cerró la página.
  Si no respondió ninguna pregunta, no se genera informe. El botón «Enviar PDF» del panel usa el mismo camino.
- Si el hosting falla, el examen no se entera: el backend reintenta al 1, 5, 15 y luego cada 30 minutos, hasta 24 horas.
- Un mismo informe no se envía dos veces por un reintento.

## Archivos

| Aquí | En el cPanel |
|---|---|
| `formularios/api/aula.php` | `/home/USUARIO/formularios.excelsius.biz/api/aula.php` |
| `aula-correo/config.example.php` | `/home/USUARIO/aula-correo/config.php` (fuera de toda carpeta pública) |

`enviados/` se crea sola dentro de `aula-correo/`. Guarda huellas de los envíos, sin datos de las familias.

La carpeta del subdominio debe estar directamente en `/home/USUARIO/`. Si estuviera dentro de `public_html`, la
configuración quedaría en una carpeta pública.

## Instalación

1. **Buzones actuales.** `matefacilacademy.org` hoy recibe en otro servidor (`192.185.129.53`). Revisar allí si hay
   buzones y copiar sus correos antes de cambiar nada.
2. **Buzón.** En el cPanel compartido agregar el dominio `matefacilacademy.org` y crear `informes@matefacilacademy.org`.
   En *Email Routing* debe quedar **Local Mail Exchanger**.
3. **DNS en Cloudflare.** Usar los valores que da el cPanel en *Email Deliverability* para MX, `mail` (con la nube gris,
   «DNS only»), SPF y DKIM. Debe haber un solo registro SPF. No tocar los registros de las webs.
4. **Clave.** Generarla y guardarla solo en el cPanel y en Render:
   ```
   node -e "console.log(require('crypto').randomBytes(32).toString('hex'))"
   ```
5. **Archivos.** Subir los dos de la tabla y escribir la clave en `config.php` (permisos 600).
6. **Render**, servicio del backend, *Environment*:

   | Variable | Valor |
   |---|---|
   | `Mail__BridgeUrl` | `https://formularios.excelsius.biz/api/aula.php` |
   | `Mail__BridgeKey` | la clave del paso 4 |

   `Mail__PortalUrl` ya vale `https://aula.matefacilacademy.org/padre/ingreso`; solo se define si cambia el dominio.

Sin estas variables el backend funciona igual que antes y no envía nada solo. Al configurarlas se envían también los
informes automáticos de las últimas 24 horas que nadie haya enviado; los anteriores se envían desde el panel.

## Comprobar

- `https://formularios.excelsius.biz/api/aula.php` por GET → `{"ok":false,"error":"method"}`.
- Enviar un informe de prueba desde la ficha del prospecto, a un correo propio de Gmail. En «Mostrar original» deben
  salir SPF y DKIM en **PASS**.

Si no llega, el registro del backend en Render dice la causa:

| Error | Causa |
|---|---|
| `config` | falta `config.php`, la clave tiene menos de 32 caracteres o un correo está mal escrito |
| `signature` | la clave de Render y la del cPanel no son iguales |
| `expired` | la hora de los dos servidores difiere más de 5 minutos |
| `storage` | PHP no puede escribir en `/home/USUARIO/aula-correo/` |
| `rate` | se pasó `maximo_por_hora` |
| `mail` | el cPanel no aceptó el correo |
| `respuesta inesperada` | respondió otra cosa que no es este PHP: ruta mal escrita o bloqueo del hosting |

## Cuando se cambie el PHP

`hosting/` no se publica solo: hay que volver a subir el archivo por File Manager.
