using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cocoa.Lib.Editor.Hotfix
{
    /// <summary>
    /// 기준 빌드의 주입된 어셈블리를 패치 컴파일용 참조로 바꿉니다. 모든 타입과 멤버를 public 으로 열어, 패치 소스가 private 멤버를 평범한 C# 로 쓸 수 있게 합니다.
    /// </summary>
    /// <remarks>
    /// 이 참조로 컴파일하면 패치 IL 은 실제로는 private 인 멤버를 직접 가리킵니다. 그대로 올리면 런타임이 접근 위반(FieldAccessException 등)을 내므로,
    /// 패치 빌더의 재작성 단계(HotfixPatchRewriter)가 그런 접근을 대상 어셈블리 안의 __HotfixAccess 통로 호출로 바꿉니다.
    /// 어셈블리 이름과 버전은 그대로 두어 패치의 참조가 실행 중 실제 어셈블리로 이어집니다. 컴파일러 생성 이름('&lt;')은 C# 로 부를 수 없어 그대로 둡니다.
    /// 컴파일 참조로만 쓰므로 메서드 본문은 "throw null" 로 비웁니다(참조 어셈블리와 같은 방식). 파일이 작아지고 쓰기가 빨라지며, 원래 IL 이 이 사본으로 새지 않습니다.
    /// </remarks>
    public static class HotfixPublicizer
    {
        public static void Publicize(AssemblyDefinition assembly)
        {
            Publicize(assembly, true);
        }

        public static void Publicize(AssemblyDefinition assembly, bool stripBodies)
        {
            foreach (TypeDefinition type in HotfixTargetSelector.AllTypes(assembly.MainModule))
            {
                if (type.Name == "<Module>" || type.Name.IndexOf('<') >= 0)
                {
                    continue;
                }

                TypeAttributes visibility = type.IsNested ? TypeAttributes.NestedPublic : TypeAttributes.Public;
                type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | visibility;

                for (int i = 0; i < type.Fields.Count; i++)
                {
                    FieldDefinition field = type.Fields[i];
                    if (field.Name.IndexOf('<') < 0)
                    {
                        field.Attributes = (field.Attributes & ~FieldAttributes.FieldAccessMask) | FieldAttributes.Public;
                    }
                }

                for (int i = 0; i < type.Methods.Count; i++)
                {
                    MethodDefinition method = type.Methods[i];
                    if (method.Name.IndexOf('<') >= 0 || (method.IsConstructor && method.IsStatic))
                    {
                        continue;
                    }

                    //== 다른 어셈블리의 가상 멤버를 재정의한 메서드도 열어 둡니다. 참조 어셈블리로만 쓰므로 재정의 접근 규칙은 컴파일러가 검사하지 않습니다.
                    method.Attributes = (method.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;
                }

                if (stripBodies)
                {
                    for (int i = 0; i < type.Methods.Count; i++)
                    {
                        MethodDefinition method = type.Methods[i];
                        if (!method.HasBody)
                        {
                            continue;
                        }

                        MethodBody body = new MethodBody(method);
                        body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                        body.Instructions.Add(Instruction.Create(OpCodes.Throw));
                        method.Body = body;
                        method.DebugInformation.SequencePoints.Clear();
                    }
                }
            }
        }
    }
}
