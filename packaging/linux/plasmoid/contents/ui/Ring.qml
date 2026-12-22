import QtQuick
import QtQuick.Shapes
import org.kde.kirigami as Kirigami

// A thin circular track with an arc over it, drawn like Plasma's system monitor rings.
Item {
    id: ring

    property real fraction: 0
    property real thickness: Math.max(2, width / 14)
    property color color: Kirigami.Theme.highlightColor
    property color trackColor: Qt.rgba(Kirigami.Theme.textColor.r, Kirigami.Theme.textColor.g, Kirigami.Theme.textColor.b, 0.15)
    property real startAngle: -90

    readonly property real radius: Math.max(0, (Math.min(width, height) - thickness) / 2)

    Shape {
        anchors.fill: parent
        layer.enabled: true
        layer.samples: 4

        ShapePath {
            strokeColor: ring.trackColor
            strokeWidth: ring.thickness
            fillColor: "transparent"
            PathAngleArc {
                centerX: ring.width / 2
                centerY: ring.height / 2
                radiusX: ring.radius
                radiusY: ring.radius
                startAngle: 0
                sweepAngle: 360
            }
        }

        ShapePath {
            strokeColor: ring.color
            strokeWidth: ring.thickness
            fillColor: "transparent"
            capStyle: ShapePath.RoundCap
            PathAngleArc {
                centerX: ring.width / 2
                centerY: ring.height / 2
                radiusX: ring.radius
                radiusY: ring.radius
                startAngle: ring.startAngle
                sweepAngle: 360 * Math.max(0, Math.min(1, ring.fraction))
            }
        }
    }
}
