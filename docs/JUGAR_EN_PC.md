# Jugar en PC (sin visor VR)

El juego se puede probar en el editor de Unity con el **XR Device Simulator**. Abre la escena
`Assets/Scenes/EC_XR_VelasqueVeranoCarlosAntonio.unity` y pulsa Play.

## Controles

| Tecla | Acción |
| --- | --- |
| W A S D | Moverse |
| Shift (mantener) | Correr |
| C (mantener) | Agacharse: menos daño por humo, más lento |
| Mouse | Mirar alrededor (el cursor queda bloqueado dentro del juego) |
| Re Pág / Av Pág | Subir / bajar la sensibilidad del mouse (se recuerda) |
| Espacio (mantener) | Mano derecha: moverla con el mouse |
| F (mantener) | Mano izquierda |
| E | Coger / soltar el extintor (a menos de 3 m) |
| Clic izquierdo | Rociar con el extintor en la mano, pulsar botones de los menús |
| V | Llamar a los sobrevivientes («Vamos») |
| P | Pedirles que esperen |
| Esc | Soltar las manos y volver a caminar (en el editor también libera el cursor) |
| F2 | Pausa; con la pausa abierta, R reinicia la evacuación |
| F1 | Mostrar / ocultar la ayuda de controles |

## Ayudas en pantalla (solo PC)

- **Objetivos:** apagar las llamas, despejar escombros y llevar a los sobrevivientes a la salida.
- **Brújula:** flecha con la distancia al siguiente objetivo.
- **Aviso de peligro:** latido y borde rojo con poco oxígeno; resplandor naranja cerca del fuego.
- **Resumen final:** tiempo, oxígeno restante, sobrevivientes a salvo y 1 a 3 estrellas.

## Mecánicas añadidas

- El fuego se propaga, vuelve a crecer si no se apaga del todo y quema el oxígeno por calor.
- Los sobrevivientes usan NavMesh, se asustan con el fuego, tosen en el humo y muestran burbujas de texto.
- La calidad de las partículas de humo se adapta sola al rendimiento de la GPU.
