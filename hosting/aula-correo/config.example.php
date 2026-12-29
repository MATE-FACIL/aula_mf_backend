<?php
/**
 * Configuración del puente de correo del aula. Copiar como config.php en /home/USUARIO/aula-correo/
 * (junto a public_html, NUNCA dentro de una carpeta pública) y no subirlo a GitHub.
 */
return [
    // La misma de Mail__BridgeKey en Render. Mínimo 32 caracteres, al azar.
    'clave' => '',
    // Buzón creado en este cPanel: su dominio debe autorizar a este servidor (SPF y DKIM).
    'remitente' => 'informes@matefacilacademy.org',
    'nombre' => 'Mate Fácil Academy',
    // Copia oculta de cada correo para el equipo. Vacío = sin copia.
    'copia' => 'informes@matefacilacademy.org',
    // Freno por si la clave se filtrara.
    'maximo_por_hora' => 100,
];
