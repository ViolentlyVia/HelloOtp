import QtQuick
import QtQuick.Layouts
import org.kde.plasma.plasmoid
import org.kde.plasma.core as PlasmaCore
import org.kde.plasma.components as PlasmaComponents3
import org.kde.plasma.extras as PlasmaExtras
import org.kde.plasma.plasma5support as P5Support
import org.kde.plasma.workspace.dbus as DBus
import org.kde.kirigami as Kirigami

// Shows HelloOtp's codes on the desktop. The widget never holds the vault: it asks the running
// HelloOtp app, which checks it is you with the system prompt and answers only plasmashell.
PlasmoidItem {
    id: root

    readonly property string service: "io.github.violentlyvia.HelloOtp"
    readonly property string objectPath: "/io/github/violentlyvia/HelloOtp"
    readonly property string iface: "io.github.violentlyvia.HelloOtp1"

    // connecting, missing, denied, setup, locked, unlocking or open
    property string phase: "connecting"
    property string message: ""
    property int locksIn: 0
    property bool callPending: false
    property bool alive: true
    property double now: Date.now()

    Plasmoid.icon: "hellootp"
    Plasmoid.title: "HelloOtp Codes"
    toolTipMainText: "HelloOtp"
    toolTipSubText: phase === "open" ? "Codes shown. Locks in " + locksIn + " s." : "Click to show your codes"

    switchWidth: Kirigami.Units.gridUnit * 12
    switchHeight: Kirigami.Units.gridUnit * 10

    Component.onDestruction: alive = false

    ListModel {
        id: codes
    }

    // Starts HelloOtp when it is not running. setsid detaches it, so it outlives this call.
    P5Support.DataSource {
        id: launcher
        engine: "executable"
        onNewData: (sourceName, data) => disconnectSource(sourceName)
    }

    function call(member, args, signature) {
        if (callPending && member === "State")
            return;
        callPending = true;
        const reply = DBus.SessionBus.asyncCall({
            service: root.service,
            path: root.objectPath,
            iface: root.iface,
            member: member,
            arguments: args || [],
            signature: signature || ""
        } as DBus.dbusMessage);
        reply.finished.connect(() => {
            if (root && root.alive) {
                root.callPending = false;
                if (reply.isError)
                    root.handleError(reply.error.name, reply.error.message);
                else
                    root.handleState(reply.value);
            }
            reply.destroy();
        });
    }

    function handleError(name, text) {
        codes.clear();
        if (name === "org.freedesktop.DBus.Error.ServiceUnknown" || name === "org.freedesktop.DBus.Error.NameHasNoOwner") {
            phase = "missing";
            message = "HelloOtp is not running.";
        } else if (name.endsWith(".Error.AccessDenied")) {
            phase = "denied";
            message = text;
        } else {
            phase = "missing";
            message = text || "HelloOtp did not answer.";
        }
    }

    function handleState(json) {
        let state;
        try {
            state = JSON.parse(json);
        } catch (e) {
            handleError("", "HelloOtp sent an answer this widget does not understand.");
            return;
        }
        phase = state.state;
        message = state.message || "";
        locksIn = state.locksIn || 0;
        updateCodes(state.codes || []);
    }

    // Updates rows in place while the list is the same, so hovering and scrolling are not reset each second.
    function updateCodes(list) {
        let same = list.length === codes.count;
        for (let i = 0; same && i < list.length; i++)
            same = codes.get(i).accountId === list[i].id;
        if (!same) {
            codes.clear();
            for (const item of list)
                codes.append({ accountId: item.id, title: item.title, subtitle: item.subtitle, code: item.code, period: item.period });
            return;
        }
        for (let i = 0; i < list.length; i++) {
            if (codes.get(i).code !== list[i].code)
                codes.setProperty(i, "code", list[i].code);
        }
    }

    function unlock() {
        if (phase === "missing") {
            launcher.connectSource("setsid -f /usr/bin/hellootp >/dev/null 2>&1");
            phase = "connecting";
            message = "Starting HelloOtp...";
        } else if (phase === "locked" || phase === "setup") {
            call("Reveal");
        }
    }

    function lock() {
        call("Hide");
    }

    Timer {
        interval: root.phase === "open" ? 1000 : root.phase === "unlocking" || root.phase === "connecting" ? 500 : 2000
        running: true
        repeat: true
        triggeredOnStart: true
        onTriggered: root.call("State")
    }

    Timer {
        interval: 250
        running: root.phase === "open"
        repeat: true
        onTriggered: root.now = Date.now()
    }

    // In a panel, closing the popup also hides the codes.
    onExpandedChanged: {
        if (!expanded && Plasmoid.formFactor !== PlasmaCore.Types.Planar && phase === "open")
            lock();
    }

    fullRepresentation: ColumnLayout {
        Layout.preferredWidth: Kirigami.Units.gridUnit * 20
        Layout.preferredHeight: Kirigami.Units.gridUnit * 20
        Layout.minimumWidth: Kirigami.Units.gridUnit * 12
        Layout.minimumHeight: Kirigami.Units.gridUnit * 10
        spacing: Kirigami.Units.smallSpacing

        PlasmaExtras.Heading {
            Layout.fillWidth: true
            level: 3
            text: "Two-Factor Codes"
            horizontalAlignment: Text.AlignHCenter
            elide: Text.ElideRight
        }

        // Locked, starting or asking: a ring with the lock in the middle, like the other cards.
        ColumnLayout {
            Layout.fillWidth: true
            Layout.fillHeight: true
            visible: root.phase !== "open"
            spacing: Kirigami.Units.largeSpacing

            Item {
                Layout.fillHeight: true
            }

            Item {
                id: badge
                Layout.alignment: Qt.AlignHCenter
                readonly property real size: Math.min(Kirigami.Units.gridUnit * 8, parent.width * 0.6)
                Layout.preferredWidth: size
                Layout.preferredHeight: size

                Ring {
                    id: badgeRing
                    anchors.fill: parent
                    fraction: root.phase === "unlocking" || root.phase === "connecting" ? 0.25 : 0

                    RotationAnimator on rotation {
                        running: root.phase === "unlocking" || root.phase === "connecting"
                        from: 0
                        to: 360
                        duration: 1200
                        loops: Animation.Infinite
                        onRunningChanged: if (!running) badgeRing.rotation = 0
                    }
                }

                Kirigami.Icon {
                    anchors.centerIn: parent
                    width: parent.width * 0.38
                    height: width
                    source: root.phase === "missing" || root.phase === "denied" ? "dialog-warning" : "object-locked"
                    opacity: root.phase === "unlocking" ? 0.5 : 1
                }

                MouseArea {
                    anchors.fill: parent
                    cursorShape: root.phase === "locked" || root.phase === "setup" || root.phase === "missing" ? Qt.PointingHandCursor : Qt.ArrowCursor
                    onClicked: root.unlock()
                }
            }

            PlasmaComponents3.Label {
                Layout.fillWidth: true
                horizontalAlignment: Text.AlignHCenter
                wrapMode: Text.WordWrap
                opacity: 0.8
                text: root.message.length > 0 ? root.message
                    : root.phase === "unlocking" ? "Confirm it is you in the prompt."
                    : root.phase === "setup" ? "HelloOtp has no vault yet."
                    : root.phase === "connecting" ? "Connecting to HelloOtp..."
                    : "Locked"
            }

            PlasmaComponents3.Button {
                Layout.alignment: Qt.AlignHCenter
                visible: root.phase === "locked" || root.phase === "setup" || root.phase === "missing"
                icon.name: root.phase === "missing" ? "media-playback-start" : "object-unlocked"
                text: root.phase === "missing" ? "Start HelloOtp" : root.phase === "setup" ? "Set up" : "Unlock"
                onClicked: root.unlock()
            }

            Item {
                Layout.fillHeight: true
            }
        }

        // Unlocked: the codes.
        PlasmaComponents3.ScrollView {
            Layout.fillWidth: true
            Layout.fillHeight: true
            visible: root.phase === "open"

            ListView {
                model: codes
                spacing: 2
                clip: true
                reuseItems: true

                delegate: CodeRow {
                    width: ListView.view.width
                    now: root.now
                    onCopyRequested: id => root.call("Copy", [id], "s")
                }

                PlasmaExtras.PlaceholderMessage {
                    anchors.centerIn: parent
                    width: parent.width - Kirigami.Units.gridUnit * 2
                    visible: codes.count === 0
                    iconName: "list-add"
                    text: "No accounts yet"
                    explanation: "Add them from the HelloOtp tray menu."
                }
            }
        }

        RowLayout {
            Layout.fillWidth: true
            visible: root.phase === "open"

            PlasmaComponents3.Label {
                Layout.fillWidth: true
                text: root.message.length > 0 ? root.message : "Locks in " + root.locksIn + " s"
                font: Kirigami.Theme.smallFont
                opacity: 0.7
                elide: Text.ElideRight
            }

            PlasmaComponents3.ToolButton {
                icon.name: "object-locked"
                text: "Lock"
                onClicked: root.lock()
            }
        }
    }
}
