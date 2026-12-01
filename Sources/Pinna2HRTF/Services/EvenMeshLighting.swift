import SceneKit

enum EvenMeshLighting {
    static func install(in scene: SCNScene, camera: SCNNode) {
        let ambient = SCNLight()
        ambient.type = .ambient
        ambient.intensity = 300
        let fill = SCNNode()
        fill.light = ambient
        scene.rootNode.addChildNode(fill)

        let rotations: [SCNVector3] = [
            SCNVector3(0, 0, 0), SCNVector3(0, Float.pi, 0),
            SCNVector3(0, Float.pi / 2, 0), SCNVector3(0, -Float.pi / 2, 0),
            SCNVector3(Float.pi / 2, 0, 0), SCNVector3(-Float.pi / 2, 0, 0)
        ]
        for rotation in rotations {
            let light = SCNLight()
            light.type = .directional
            light.intensity = 110
            light.castsShadow = false
            let node = SCNNode()
            node.light = light
            node.eulerAngles = rotation
            scene.rootNode.addChildNode(node)
        }

        let key = SCNLight()
        key.type = .directional
        key.intensity = 500
        key.castsShadow = false
        let keyNode = SCNNode()
        keyNode.light = key
        keyNode.eulerAngles = SCNVector3(-0.45, -0.5, 0)
        camera.addChildNode(keyNode)
    }
}

enum CameraView: String, CaseIterable {
    case front = "Front", left = "Left", right = "Right"

    init(side: EarSide?) { self = side == .right ? .right : .left }

    func aim(_ camera: SCNNode, at center: SIMD3<Float>, distance: Float) {
        let offset: SIMD3<Float> = self == .front ? SIMD3(1, 0, 0.08) : SIMD3(0, self == .right ? -1 : 1, 0.08)
        camera.simdPosition = center + offset * distance
        camera.constraints = nil
        camera.look(at: SCNVector3(center), up: SCNVector3(0, 0, 1), localFront: SCNVector3(0, 0, -1))
    }
}

extension SCNNode {
    static func camera(in scene: SCNScene, zFar: CGFloat, zNear: Double? = nil) -> SCNNode {
        let camera = SCNCamera()
        camera.fieldOfView = 38
        camera.zFar = zFar
        if let zNear { camera.zNear = zNear }
        let node = SCNNode()
        node.camera = camera
        scene.rootNode.addChildNode(node)
        EvenMeshLighting.install(in: scene, camera: node)
        return node
    }

    func look(at target: SCNNode) {
        let constraint = SCNLookAtConstraint(target: target)
        constraint.isGimbalLockEnabled = true
        constraint.worldUp = SCNVector3(0, 0, 1)
        constraints = [constraint]
    }
}
